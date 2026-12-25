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
        Assert.NotEqual(LocalAiCoordinatorMessages.NoReportsYet, reply.Text);
        Assert.Equal(["Create", "Start", "Ask"], _calls);
        var system = Assert.Single(_session.Messages, message => message.Role == "system");
        Assert.Equal(LocalAiPrompt.SystemPromptWithoutReports, system.Content);
        var user = Assert.Single(_session.Messages, message => message.Role == "user");
        Assert.Contains(LocalAiReportContextBuilder.EmptyReportsMessage, user.Content, StringComparison.Ordinal);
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

    private LocalAiCoordinator CreateCoordinator() => new(_settings, _history,
        _ => new(_driveAvailable, "NTFS", LocalAiPins.MinimumFreeBytes, LocalAiPins.RecommendedRamBytes, "E:", true),
        (_, artifact, _, _) =>
        {
            _calls.Add(artifact.Kind.ToString());
            return Task.FromResult(new LocalAiDownloadResult(_downloadFailure, false, null, string.Empty));
        },
        (_, _) =>
        {
            _calls.Add("Create");
            return _session;
        });

    private async Task EnableWithArtifactsAsync(LocalAiCoordinator coordinator)
    {
        var folder = _settings.EffectiveModelFolder;
        var runtime = Path.Combine(folder, "runtime");
        Directory.CreateDirectory(runtime);
        File.WriteAllText(Path.Combine(runtime, LocalAiServerArguments.ServerFileName), string.Empty);
        File.WriteAllText(Path.Combine(folder, LocalAiPins.ModelFileName), string.Empty);
        await coordinator.SetEnabledAsync(true, CancellationToken.None);
    }

    private async Task<LocalAiCoordinator> CreateRunningCoordinatorAsync()
    {
        var coordinator = CreateCoordinator();
        await EnableWithArtifactsAsync(coordinator);
        Assert.True((await coordinator.AskAsync("Quel est le bilan ?", CancellationToken.None)).Succeeded);
        _calls.Clear();
        return coordinator;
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

        public Task<ReportHistoryLoadResult> LoadAsync(CancellationToken ct) =>
            Task.FromResult(new ReportHistoryLoadResult { Index = new() { Reports = Reports } });

        public Task<ReportSaveResult> SaveAsync(ReportEntry report, CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportEntry?> GetLatestAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<ReportEntry?> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
}
