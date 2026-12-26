using System.Diagnostics;
using Virgil.Contracts;
using Virgil.Core.LocalAi;
using Virgil.Core.Reports;
using Virgil.Infrastructure.LocalAi;
using Virgil.Infrastructure.Storage;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiCoordinatorTests : IDisposable
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);
    private readonly string _root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly List<string> _calls = [];
    private readonly StubHistory _history = new();
    private readonly StubSession _session;
    private readonly JsonLocalAiSettingsStore _settings;
    private bool _driveAvailable = true;
    private LocalAiDownloadFailure _downloadFailure;

    public LocalAiCoordinatorTests()
    {
        _settings = new(new VirgilPaths(_root, _root));
        _session = new(_calls);
    }

    [Fact]
    public async Task DisabledByDefaultDoesNotStartOrDownload()
    {
        await using var coordinator = CreateCoordinator();

        Assert.False(coordinator.GetSnapshot().Enabled);
        var reply = await coordinator.AskAsync("Quel est le bilan ?", CancellationToken.None);

        Assert.Equal(LocalAiCoordinatorMessages.ModuleDisabled, reply.Text);
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task InstallationWithoutConsentDoesNotDownload()
    {
        await using var coordinator = CreateCoordinator();
        var download = await coordinator.InstallAsync(false, null, CancellationToken.None);

        Assert.False(download.Succeeded);
        Assert.Equal(LocalAiCoordinatorMessages.ConsentRequired, download.Message);
        Assert.Empty(_calls);
    }

    [Theory]
    [InlineData(LocalAiDownloadFailure.None)]
    [InlineData(LocalAiDownloadFailure.OfflineOrTimeout)]
    public async Task InstallationStopsBeforeRuntimeAndDownloadsModelOnlyAfterSuccess(LocalAiDownloadFailure failure)
    {
        await using var coordinator = await CreateRunningCoordinatorAsync();
        _downloadFailure = failure;

        var download = await coordinator.InstallAsync(true, null, CancellationToken.None);

        Assert.Equal(failure, download.Failure);
        if (download.Succeeded)
            Assert.Equal(LocalAiCoordinatorMessages.DownloadReady, download.Message);
        Assert.Equal(download.Succeeded
            ? ["Stop", "Dispose", "RuntimeArchive", "Model"]
            : new[] { "Stop", "Dispose", "RuntimeArchive" }, _calls);
        Assert.False(coordinator.GetSnapshot().IsServerRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownCancelsInFlightBackendBeforeClosingSession(bool dispose)
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        using var fallback = new CancellationTokenSource();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.OnAsk = async ct =>
        {
            using var registration = ct.Register(() => _calls.Add("Cancel"));
            entered.SetResult(ct);
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("The question should have been cancelled.");
        };

        var question = coordinator.AskAsync("Quel est le bilan ?", fallback.Token);
        try
        {
            var backendToken = await entered.Task.WaitAsync(TestTimeout);
            var shutdown = dispose ? coordinator.DisposeAsync().AsTask() : coordinator.StopServerAsync(CancellationToken.None);
            await shutdown.WaitAsync(TestTimeout);

            Assert.True(backendToken.IsCancellationRequested);
            Assert.Equal(LocalAiServerFailure.Cancelled, (await question.WaitAsync(TestTimeout)).ServerFailure);
            Assert.Equal(["Create", "Start", "Ask", "Cancel", "Stop", "Dispose"], _calls);
        }
        finally { fallback.Cancel(); }
    }

    [Fact]
    public async Task GreetingReachesBackendWithEmptyHistory()
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        _history.Reports = [];
        _session.OnAsk = _ => Task.FromResult(new LocalAiAnswer(
            LocalAiServerFailure.None, "Bonjour. Que puis-je faire pour vous ?", string.Empty));

        var reply = await coordinator.AskAsync("salut", CancellationToken.None);

        Assert.True(reply.Succeeded);
        Assert.Equal("Bonjour. Que puis-je faire pour vous ?", reply.Text);
        Assert.Equal(["Create", "Start", "Ask"], _calls);
        var system = Assert.Single(_session.Messages, message => message.Role == "system");
        Assert.Equal(LocalAiPrompt.SystemPromptWithoutReports, system.Content);
        var user = Assert.Single(_session.Messages, message => message.Role == "user");
        Assert.Contains(LocalAiReportContextBuilder.EmptyReportsMessage, user.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RemembersTheThreeMostRecentSuccessfulExchanges()
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        for (var turn = 1; turn <= 4; turn++)
        {
            _session.OnAsk = _ => Task.FromResult(new LocalAiAnswer(
                LocalAiServerFailure.None, $"Answer {turn}.", string.Empty));
            Assert.True((await coordinator.AskAsync($"Question {turn}", default)).Succeeded);
        }

        Assert.True((await coordinator.AskAsync("Follow-up", default)).Succeeded);

        Assert.Equal(8, _session.Messages.Count);
        Assert.Equal(["Question 2", "Answer 2.", "Question 3", "Answer 3.", "Question 4", "Answer 4."],
            _session.Messages.Skip(1).SkipLast(1).Select(message => message.Content));
    }

    [Fact]
    public async Task ForgetsRejectedFailedAndCancelledExchanges()
    {
        await using var coordinator = await CreateRunningCoordinatorAsync();
        _session.OnAsk = _ => Task.FromResult(new LocalAiAnswer(LocalAiServerFailure.None, "Disk usage is 98 %.", ""));
        Assert.Equal(LocalAiFilterReason.UnverifiedNumber,
            (await coordinator.AskAsync("Rejected", default)).FilterReason);
        _session.OnAsk = _ => Task.FromResult(new LocalAiAnswer(LocalAiServerFailure.NotRunning, null, "Offline"));
        Assert.Equal(LocalAiServerFailure.NotRunning, (await coordinator.AskAsync("Failed", default)).ServerFailure);

        using var cancellation = new CancellationTokenSource();
        _session.OnAsk = _ =>
        {
            cancellation.Cancel();
            return Task.FromResult(new LocalAiAnswer(LocalAiServerFailure.None, "Late answer.", ""));
        };
        Assert.Equal(LocalAiServerFailure.Cancelled,
            (await coordinator.AskAsync("Cancelled", cancellation.Token)).ServerFailure);

        _session.OnAsk = null;
        Assert.True((await coordinator.AskAsync("Follow-up", default)).Succeeded);
        Assert.Equal(4, _session.Messages.Count);
        Assert.Equal("Quel est le bilan ?", _session.Messages[1].Content);
    }

    [Theory]
    [InlineData(600, 4)]
    [InlineData(700, 2)]
    [InlineData(2_101, 0)]
    public async Task ConversationBudgetKeepsOnlyWholeRecentExchanges(int answerLength, int expectedMessages)
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        for (var turn = 'a'; turn <= 'c'; turn++)
        {
            _session.OnAsk = _ => Task.FromResult(new LocalAiAnswer(
                LocalAiServerFailure.None, new string(turn, answerLength), ""));
            Assert.True((await coordinator.AskAsync(new string(turn, 900), default)).Succeeded);
        }

        await coordinator.AskAsync("Follow-up", default);
        var previous = _session.Messages.Skip(1).SkipLast(1).Select(message => message.Content).ToArray();
        var expected = new[] { new string('b', 900), new string('b', answerLength),
            new string('c', 900), new string('c', answerLength) };
        Assert.Equal(expected.TakeLast(expectedMessages), previous);
        Assert.InRange(previous.Sum(content => content.Length), 0, 3_000);
    }

    [Fact]
    public async Task ClearConversationAlsoForgetsAReplyStillInFlight()
    {
        await using var coordinator = await CreateRunningCoordinatorAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<LocalAiAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.OnAsk = _ =>
        {
            entered.SetResult();
            return reply.Task.WaitAsync(TestTimeout);
        };

        var asking = coordinator.AskAsync("Pending question", default);
        await entered.Task.WaitAsync(TestTimeout);
        coordinator.ClearConversation();
        reply.SetResult(new(LocalAiServerFailure.None, "Late answer.", ""));
        Assert.True((await asking.WaitAsync(TestTimeout)).Succeeded);

        _session.OnAsk = null;
        Assert.True((await coordinator.AskAsync("New conversation", default)).Succeeded);
        Assert.Equal(2, _session.Messages.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoryErrorsOnlyPreventChatWhenNoReportsWereRead(bool hasReports)
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        _history.Errors = ["Unreadable report"];
        if (!hasReports)
            _history.Reports = [];

        var reply = await coordinator.AskAsync("Hello", default);

        Assert.Equal(hasReports, reply.Succeeded);
        if (hasReports)
            Assert.Contains("Ask", _calls);
        else
        {
            Assert.DoesNotContain("Ask", _calls);
            Assert.Equal(LocalAiCoordinatorMessages.ReportsUnreadable, reply.Text);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task ReadsReportAvailabilityWithoutStartingTheRuntime(int count, bool hasErrors)
    {
        await using var coordinator = CreateCoordinator();
        _history.Reports = Enumerable.Range(0, count).Select(_ => new ReportEntry()).ToArray();
        _history.Errors = hasErrors ? ["Unreadable report"] : [];

        Assert.Equal(new LocalAiReportAvailability(count, count == 0 && hasErrors),
            await coordinator.GetReportAvailabilityAsync(default));
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task ReportsReachBackendNewestFirstWithoutWritingHistory()
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        _history.Reports =
        [
            new() { Title = "Old report", Date = DateTimeOffset.UnixEpoch },
            new() { Title = "New report", Date = DateTimeOffset.UnixEpoch.AddDays(1) }
        ];

        var reply = await coordinator.AskAsync("Quel est le bilan ?", CancellationToken.None);

        Assert.True(reply.Succeeded);
        var system = Assert.Single(_session.Messages, message => message.Role == "system");
        Assert.Equal(LocalAiPrompt.SystemPrompt, system.Content);
        var user = Assert.Single(_session.Messages, message => message.Role == "user");
        var report = user.Content.Split(LocalAiPrompt.ReportCloseTag, StringSplitOptions.None)[0];
        Assert.StartsWith(LocalAiPrompt.ReportOpenTag, report, StringComparison.Ordinal);
        var newest = report.IndexOf("New report", StringComparison.Ordinal);
        Assert.InRange(newest, 0, report.IndexOf("Old report", StringComparison.Ordinal) - 1);
        Assert.Equal("Old report", _history.Reports[0].Title);
    }

    [Fact]
    public async Task QuestionOverLimitDoesNotCreateSession()
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        var reply = await coordinator.AskAsync(new string('q', 1_001), CancellationToken.None);

        Assert.Equal(LocalAiCoordinatorMessages.QuestionTooLong, reply.Text);
        Assert.Empty(_calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingDriveOrExecutableStopsSessionAndReturnsClearError(bool missingDrive)
    {
        await using var coordinator = await CreateRunningCoordinatorAsync();
        if (missingDrive)
            _driveAvailable = false;
        else
            File.Delete(Path.Combine(_settings.EffectiveModelFolder, "runtime", LocalAiServerArguments.ServerFileName));

        var reply = await coordinator.AskAsync("Quel est le bilan ?", CancellationToken.None);

        Assert.Equal(LocalAiCoordinatorMessages.FolderMissing, reply.Text);
        Assert.Equal(["Stop", "Dispose"], _calls);
        Assert.False(coordinator.GetSnapshot().IsServerRunning);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ActivationRequiresBothFiles(bool runtime)
    {
        await using var coordinator = CreateCoordinator();
        var folder = _settings.EffectiveModelFolder;
        var directory = Directory.CreateDirectory(Path.Combine(folder, "runtime"));
        File.WriteAllText(runtime ? Path.Combine(directory.FullName, LocalAiServerArguments.ServerFileName)
            : Path.Combine(folder, LocalAiPins.ModelFileName), string.Empty);
        var before = coordinator.GetSnapshot();
        Assert.True(before.Precheck.CanActivate);
        Assert.False(before.Enabled);
        Assert.Equal(before, await coordinator.SetEnabledAsync(true, default));
    }

    [Fact]
    public async Task SnapshotReportsStorageAndNormalizedDefault()
    {
        await using var coordinator = CreateCoordinator();
        var snapshot = coordinator.GetSnapshot();
        Assert.Equal("E:", snapshot.DriveRoot);
        Assert.True(snapshot.IsRemovableDrive);
        Assert.Equal("NTFS", snapshot.FileSystem);
        Assert.Equal(LocalAiPins.MinimumFreeBytes, snapshot.FreeBytes);
        Assert.True(snapshot.IsDefaultFolder);
        Assert.True((await coordinator.SetModelFolderAsync(Path.Combine(snapshot.ModelFolder, "."), default)).IsDefaultFolder);
        Assert.False((await coordinator.SetModelFolderAsync(Path.Combine(_root, "usb"), default)).IsDefaultFolder);
    }

    [Fact]
    public async Task ManualStopPublishesOutsideTheGateAndKeepsTheConversation()
    {
        var clock = new TestClock();
        await using var coordinator = await CreateRunningCoordinatorAsync(clock);
        var observed = new List<(bool Running, bool Enabled, bool GateAvailable)>();
        coordinator.ServerStateChanged += (_, _) => throw new InvalidOperationException();
        coordinator.ServerStateChanged += (_, _) => observed.Add((coordinator.IsServerRunning,
            coordinator.GetSnapshot().Enabled, coordinator.SetEnabledAsync(true, default).IsCompletedSuccessfully));

        await coordinator.StopServerAsync(default).WaitAsync(TestTimeout);
        await coordinator.StopServerAsync(default).WaitAsync(TestTimeout);

        Assert.False(coordinator.IsServerRunning);
        Assert.Equal((false, true, true), Assert.Single(observed));
        Assert.Null(clock.Advance(IdleTimeout));
        _calls.Clear();
        Assert.True((await coordinator.AskAsync("Et ensuite ?", default)).Succeeded);
        Assert.Equal(["Create", "Start", "Ask"], _calls);
        Assert.Contains(_session.Messages, message => message.Content == "Quel est le bilan ?");
        Assert.Equal([(false, true, true), (true, true, true)], observed);
    }

    [Fact]
    public async Task EngineSleepsAtTheDeadlineAndRestartsOnTheNextQuestion()
    {
        var clock = new TestClock();
        await using var coordinator = await CreateRunningCoordinatorAsync(clock);
        var states = new List<bool>();
        coordinator.ServerStateChanged += (_, _) => states.Add(coordinator.IsServerRunning);

        Assert.Null(clock.Advance(IdleTimeout - TimeSpan.FromTicks(1)));
        Assert.True(coordinator.IsServerRunning);
        clock.Advance(TimeSpan.FromTicks(1))!();

        Assert.Equal([false], states);
        Assert.True(coordinator.GetSnapshot().Enabled);
        Assert.Equal(["Stop", "Dispose"], _calls);
        _calls.Clear();
        Assert.True((await coordinator.AskAsync("Et ensuite ?", default)).Succeeded);
        Assert.Equal(["Create", "Start", "Ask"], _calls);
        Assert.Equal([false, true], states);
    }

    [Fact]
    public async Task TimerStaysDisarmedUntilGenerationFinishes()
    {
        var clock = new TestClock();
        await using var coordinator = await CreateRunningCoordinatorAsync(clock);
        var answer = new TaskCompletionSource<LocalAiAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.OnAsk = token =>
        {
            entered.SetResult(token);
            return answer.Task.WaitAsync(token);
        };

        var asking = coordinator.AskAsync("Et ensuite ?", default);
        try
        {
            var token = await entered.Task.WaitAsync(TestTimeout);
            Assert.Null(clock.Advance(IdleTimeout * 3));
            Assert.True(coordinator.IsServerRunning);
            Assert.False(token.IsCancellationRequested);
        }
        finally
        {
            answer.TrySetResult(new(LocalAiServerFailure.None, "Le rapport est disponible.", string.Empty));
        }

        Assert.True((await asking.WaitAsync(TestTimeout)).Succeeded);
        clock.Advance(IdleTimeout)!();
        Assert.False(coordinator.IsServerRunning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdleCallbackCannotStopTheEngineWhenAQuestionQueues(bool callbackRunsLate)
    {
        var clock = new TestClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseProbe = new ManualResetEventSlim();
        var blockProbe = false;
        await using var coordinator = await CreateRunningCoordinatorAsync(clock, () =>
        {
            if (!blockProbe)
                return;
            entered.TrySetResult();
            if (!releaseProbe.Wait(TestTimeout))
                throw new TimeoutException();
        });
        blockProbe = true;
        var holdingGate = Task.Run(() => coordinator.SetEnabledAsync(true, default));
        Task<LocalAiAssistantReply> asking;
        try
        {
            await entered.Task.WaitAsync(TestTimeout);
            var callback = clock.Advance(IdleTimeout);
            Assert.NotNull(callback);
            if (!callbackRunsLate)
                callback();
            asking = coordinator.AskAsync("Et ensuite ?", default);
            if (callbackRunsLate)
                callback();
        }
        finally
        {
            releaseProbe.Set();
        }

        await holdingGate.WaitAsync(TestTimeout);
        Assert.True((await asking.WaitAsync(TestTimeout)).Succeeded);
        Assert.True(coordinator.IsServerRunning);
        Assert.Equal(["Ask"], _calls);
        clock.Advance(IdleTimeout)!();
        Assert.False(coordinator.IsServerRunning);
    }

    [Fact]
    public async Task RejectedQuestionRearmsTheTimerAndAnOldCallbackCannotShortenTheNewDelay()
    {
        var clock = new TestClock();
        await using var coordinator = await CreateRunningCoordinatorAsync(clock);
        var oldCallback = clock.Advance(IdleTimeout);
        Assert.NotNull(oldCallback);

        Assert.False((await coordinator.AskAsync(" ", default)).Succeeded);
        oldCallback();
        Assert.True(coordinator.IsServerRunning);
        clock.Advance(IdleTimeout)!();
        Assert.False(coordinator.IsServerRunning);
    }

    [Fact]
    public async Task DisposalDisarmsAndDisposesTheTimerAndNeutralizesAnAlreadyQueuedCallback()
    {
        var clock = new TestClock();
        await using var coordinator = await CreateRunningCoordinatorAsync(clock);
        var callback = clock.Advance(IdleTimeout);
        Assert.NotNull(callback);

        await coordinator.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        callback();
        Assert.Null(clock.Advance(IdleTimeout));
        Assert.True(clock.TimerDisposed);
        Assert.False(coordinator.IsServerRunning);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => coordinator.AskAsync("Et ensuite ?", default));
        Assert.Equal(["Stop", "Dispose"], _calls);
    }

    [Fact]
    public async Task UninstallDeletesOnlyAllowlistedArtifactsAndPublishesAfterReleasingTheGate()
    {
        var folder = Path.Combine(_root, "custom");
        await _settings.SaveAsync(_settings.Current with { ModelFolder = folder, AllowNetwork = true }, default);
        await using var coordinator = await CreateRunningCoordinatorAsync();
        var known = new[] { LocalAiPins.ModelFileName, LocalAiPins.ModelFileName + ".part", LocalAiPins.LlamaArchiveName,
            LocalAiPins.LlamaArchiveName + ".part", "runtime/llama-server.exe", "runtime/.virgil-runtime.sha256",
            "runtime/sub/library.dll", $"runtime.tmp-{new string('a', 32)}/extracting" };
        var foreign = new[] { "notes.txt", "MesPhotos/photo.jpg", "autre.gguf", "autre.part", "runtime.tmp-xyz/peer",
            $"runtime.tmp-{new string('C', 32)}/peer", $"Runtime.tmp-{new string('b', 32)}/peer", $"runtime.tmp-{new string('d', 32)}" };
        foreach (var name in known.Concat(foreign))
        {
            var path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, name);
        }
        File.WriteAllBytes(Path.Combine(folder, LocalAiPins.ModelFileName), new byte[1_200_000]);
        var expectedBytes = known.Sum(name => new FileInfo(Path.Combine(folder, name)).Length);
        var observed = new List<(bool Running, bool Enabled, bool GateAvailable)>();
        coordinator.ServerStateChanged += (_, _) => observed.Add((coordinator.IsServerRunning,
            coordinator.GetSnapshot().Enabled, coordinator.SetEnabledAsync(false, default).IsCompletedSuccessfully));

        var result = await coordinator.UninstallAsync(default).WaitAsync(TestTimeout);

        Assert.True(result.Succeeded);
        Assert.Equal(known.Length, result.DeletedFiles);
        Assert.Equal(expectedBytes, result.FreedBytes);
        Assert.Equal("Module IA supprimé. Place libérée : 1,2 Mo", result.Message);
        Assert.Equal(["Stop", "Dispose"], _calls);
        Assert.Equal((false, false, true), Assert.Single(observed));
        Assert.False(result.Snapshot.Enabled);
        Assert.False(result.Snapshot.IsServerRunning);
        Assert.False(result.Snapshot.IsModelInstalled);
        Assert.False(result.Snapshot.IsRuntimeInstalled);
        var saved = new JsonLocalAiSettingsStore(new VirgilPaths(_root, _root)).Current;
        Assert.False(saved.Enabled);
        Assert.True(saved.AllowNetwork);
        Assert.Equal(folder, saved.ModelFolder);
        Assert.True(Directory.Exists(folder));
        Assert.All(known, name => Assert.False(File.Exists(Path.Combine(folder, name))));
        Assert.False(Directory.Exists(Path.Combine(folder, "runtime")));
        Assert.False(Directory.Exists(Path.Combine(folder, $"runtime.tmp-{new string('a', 32)}")));
        Assert.All(foreign, name => Assert.Equal(name, File.ReadAllText(Path.Combine(folder, name))));
    }

    [Fact]
    public async Task UninstallForgetsTheConversationAcrossReinstallation()
    {
        await using var coordinator = await CreateRunningCoordinatorAsync();
        Assert.True((await coordinator.UninstallAsync(default)).Succeeded);
        Assert.True((await coordinator.InstallAsync(true, null, default)).Succeeded);
        await EnableWithArtifactsAsync(coordinator);

        Assert.True((await coordinator.AskAsync("Et ensuite ?", default)).Succeeded);
        Assert.DoesNotContain(_session.Messages, message => message.Content == "Quel est le bilan ?");
    }

    [Fact]
    public async Task UninstallCancelsTheCurrentQuestionBeforeRemovingTheArtifacts()
    {
        await using var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _session.OnAsk = async token =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token).WaitAsync(TestTimeout);
            throw new InvalidOperationException("The question should have been cancelled.");
        };

        var question = coordinator.AskAsync("Quel est le bilan ?", default);
        await entered.Task.WaitAsync(TestTimeout);
        var result = await coordinator.UninstallAsync(default).WaitAsync(TestTimeout);

        Assert.Equal(LocalAiServerFailure.Cancelled, (await question.WaitAsync(TestTimeout)).ServerFailure);
        Assert.True(result.Succeeded);
        Assert.Equal(2, result.DeletedFiles);
        Assert.Equal(["Create", "Start", "Ask", "Stop", "Dispose"], _calls);
    }

    [Theory]
    [InlineData("runtime")]
    [InlineData("runtime/sub")]
    public async Task UninstallRemovesDirectoryLinksWithoutTraversingThem(string relativeLink)
    {
        var target = Directory.CreateDirectory(Path.Combine(_root, "outside-model")).FullName;
        var witness = Path.Combine(target, "witness.txt");
        File.WriteAllText(witness, "outside");
        var link = Path.Combine(_settings.EffectiveModelFolder, relativeLink);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (OperatingSystem.IsWindows())
        {
            using var command = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
                { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true })!;
            var errors = command.StandardError.ReadToEndAsync();
            await command.WaitForExitAsync().WaitAsync(TestTimeout);
            Assert.True(command.ExitCode == 0, await errors);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        await using var coordinator = CreateCoordinator();
        var result = await coordinator.UninstallAsync(default);

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.DeletedFiles);
        Assert.Equal(0L, result.FreedBytes);
        Assert.False(Directory.Exists(link));
        Assert.Equal("outside", File.ReadAllText(witness));
    }

    [Fact]
    public async Task UninstallDisablesTheModuleWhenTheModelDirectoryIsMissing()
    {
        await using var coordinator = CreateCoordinator();
        await _settings.SaveAsync(_settings.Current with { Enabled = true }, default);
        var result = await coordinator.UninstallAsync(default);

        Assert.False(result.Succeeded);
        Assert.False(result.Snapshot.Enabled);
        Assert.Equal(0, result.DeletedFiles);
        Assert.Equal(0L, result.FreedBytes);
        Assert.Equal(LocalAiCoordinatorMessages.UninstallFolderMissing, result.Message);
    }

    [Fact]
    public async Task UninstallIsIdempotentWhenTheFolderRemainsPresent()
    {
        await using var coordinator = CreateCoordinator();
        Directory.CreateDirectory(_settings.EffectiveModelFolder);
        var empty = await coordinator.UninstallAsync(default);
        Assert.True(empty.Succeeded);
        Assert.Equal(LocalAiCoordinatorMessages.UninstallComplete, empty.Message);
        await EnableWithArtifactsAsync(coordinator);
        Assert.Equal(2, (await coordinator.UninstallAsync(default)).DeletedFiles);
        Assert.Equal(empty, await coordinator.UninstallAsync(default));
    }

    [Fact]
    public async Task UninstallPreservesADirectoryNamedLikeAnArtifactAndContinues()
    {
        await using var coordinator = CreateCoordinator();
        var collision = Directory.CreateDirectory(Path.Combine(_settings.EffectiveModelFolder, LocalAiPins.ModelFileName));
        var partial = collision.FullName + ".part";
        File.WriteAllText(partial, "part");
        var result = await coordinator.UninstallAsync(default);
        Assert.False(result.Succeeded);
        Assert.Equal(LocalAiCoordinatorMessages.UninstallFailed, result.Message);
        Assert.Equal((1, 4L), (result.DeletedFiles, result.FreedBytes));
        Assert.True(collision.Exists);
        Assert.False(File.Exists(partial));
    }

    [Fact]
    public async Task CancelledUninstallDisablesTheModuleButKeepsItsFiles()
    {
        await using var coordinator = await CreateRunningCoordinatorAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.UninstallAsync(cancellation.Token));
        var snapshot = coordinator.GetSnapshot();
        Assert.False(snapshot.Enabled);
        Assert.False(snapshot.IsServerRunning);
        Assert.True(snapshot.IsModelInstalled);
        Assert.True(snapshot.IsRuntimeInstalled);
    }

    private LocalAiCoordinator CreateCoordinator(TestClock? clock = null, Action? onProbe = null) => new(_settings, _history,
        _ =>
        {
            onProbe?.Invoke();
            return new(_driveAvailable, "NTFS", LocalAiPins.MinimumFreeBytes, LocalAiPins.RecommendedRamBytes, "E:", true);
        },
        (_, artifact, _, _) =>
        {
            _calls.Add(artifact.Kind.ToString());
            return Task.FromResult(new LocalAiDownloadResult(_downloadFailure, false, null, string.Empty));
        },
        (_, _) =>
        {
            _calls.Add("Create");
            return _session;
        }, idleTimeout: clock is null ? null : IdleTimeout, timeProvider: clock);

    private async Task EnableWithArtifactsAsync(LocalAiCoordinator coordinator)
    {
        var folder = _settings.EffectiveModelFolder;
        var runtime = Path.Combine(folder, "runtime");
        Directory.CreateDirectory(runtime);
        File.WriteAllText(Path.Combine(runtime, LocalAiServerArguments.ServerFileName), string.Empty);
        File.WriteAllText(Path.Combine(folder, LocalAiPins.ModelFileName), string.Empty);
        await coordinator.SetEnabledAsync(true, CancellationToken.None);
    }

    private async Task<LocalAiCoordinator> CreateRunningCoordinatorAsync(TestClock? clock = null, Action? onProbe = null)
    {
        var coordinator = CreateCoordinator(clock, onProbe);
        await EnableWithArtifactsAsync(coordinator);
        Assert.True((await coordinator.AskAsync("Quel est le bilan ?", CancellationToken.None)).Succeeded);
        _calls.Clear();
        return coordinator;
    }

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    private sealed class TestClock : TimeProvider
    {
        private TestTimer? _timer;
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public bool TimerDisposed => _timer?.Disposed == true;

        public Action? Advance(TimeSpan elapsed)
        {
            _timestamp += elapsed.Ticks;
            return _timer?.TakeDueCallback();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Null(_timer);
            Assert.Equal(Timeout.InfiniteTimeSpan, dueTime);
            _timer = new(this, callback, state);
            _timer.Change(dueTime, period);
            return _timer;
        }

        private sealed class TestTimer(TestClock clock, TimerCallback callback, object? state) : ITimer
        {
            private long? _dueAt;
            public bool Disposed { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.False(Disposed);
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                _dueAt = dueTime == Timeout.InfiniteTimeSpan ? null : clock.GetTimestamp() + dueTime.Ticks;
                return true;
            }

            public Action? TakeDueCallback()
            {
                if (_dueAt is not long dueAt || dueAt > clock.GetTimestamp())
                    return null;
                _dueAt = null;
                return () => callback(state);
            }

            public void Dispose() { Disposed = true; _dueAt = null; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class StubSession(List<string> calls) : ILocalAiRuntimeSession
    {
        public bool IsRunning { get; private set; }
        public Func<CancellationToken, Task<LocalAiAnswer>>? OnAsk { get; set; }
        public IReadOnlyList<LocalAiChatMessage> Messages { get; private set; } = [];
        public Task<LocalAiServerFailure> StartAsync(CancellationToken ct)
        {
            calls.Add("Start");
            IsRunning = true;
            return Task.FromResult(LocalAiServerFailure.None);
        }

        public Task StopAsync(CancellationToken ct)
        {
            calls.Add("Stop");
            IsRunning = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            calls.Add("Dispose");
            IsRunning = false;
            return ValueTask.CompletedTask;
        }

        public Task<LocalAiAnswer> AskAsync(IReadOnlyList<LocalAiChatMessage> messages, CancellationToken ct)
        {
            calls.Add("Ask");
            Messages = messages;
            return OnAsk?.Invoke(ct) ?? Task.FromResult(new LocalAiAnswer(
                LocalAiServerFailure.None, "Le rapport est disponible.", string.Empty));
        }
    }

    private sealed class StubHistory : IReportHistoryService
    {
        public IReadOnlyList<ReportEntry> Reports { get; set; } = [new() { Title = "Stored report" }];
        public IReadOnlyList<string> Errors { get; set; } = [];

        public Task<ReportHistoryLoadResult> LoadAsync(CancellationToken ct) =>
            Task.FromResult(new ReportHistoryLoadResult { Index = new() { Reports = Reports }, Errors = Errors });

        public Task<ReportSaveResult> SaveAsync(ReportEntry report, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportEntry?> GetLatestAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportEntry?> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
}
