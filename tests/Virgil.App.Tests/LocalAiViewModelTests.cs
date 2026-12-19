using Virgil.App.ViewModels;
using Virgil.Core.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiViewModelTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void StartsDisabledAndWithoutDownloadConsent()
    {
        var vm = new LocalAiViewModel(new StubCoordinator());

        Assert.False(vm.IsEnabled);
        Assert.False(vm.CanTalkToVirgil);
        Assert.False(vm.HasDownloadConsent);
    }

    [Fact]
    public async Task EnablingAllowsChatAndDisplaysTheRamWarning()
    {
        var coordinator = new StubCoordinator();
        var vm = new LocalAiViewModel(coordinator);

        await vm.SetEnabledCommand.ExecuteAsync(true);

        Assert.True(vm.CanTalkToVirgil);
        Assert.True(vm.CanActivate);
        Assert.True(vm.HasRamWarning);
        Assert.Equal(LocalAiPrecheck.LowRam, vm.RamWarning);
    }

    [Fact]
    public async Task InstallRequiresConsentAndShowsProgress()
    {
        var coordinator = new StubCoordinator();
        var vm = new LocalAiViewModel(coordinator);
        var halfDownloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.DownloadPercent) && vm.DownloadPercent == 50)
                halfDownloaded.TrySetResult();
        };
        coordinator.Download = async (progress, _) =>
        {
            progress!.Report(new(LocalAiDownloadPhase.Downloading, 50, 100));
            await halfDownloaded.Task.WaitAsync(TestTimeout);
            return new(LocalAiDownloadFailure.None, false, null, LocalAiCoordinatorMessages.DownloadReady);
        };

        await vm.InstallCommand.ExecuteAsync(null);
        Assert.Equal(0, coordinator.InstallCalls);
        Assert.Equal(LocalAiCoordinatorMessages.ConsentRequired, vm.DownloadStatus);
        vm.HasDownloadConsent = true;
        Assert.True(vm.InstallCommand.CanExecute(null));
        await vm.InstallCommand.ExecuteAsync(null);

        Assert.Equal(100, vm.DownloadPercent);
        Assert.True(vm.IsRuntimeInstalled);
        Assert.True(vm.IsModelInstalled);
        Assert.False(vm.HasDownloadConsent);
    }

    [Fact]
    public async Task CancelDownloadCancelsTheInstallationToken()
    {
        var coordinator = new StubCoordinator
        {
            Download = async (_, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).WaitAsync(TestTimeout);
                throw new InvalidOperationException("The download should have been cancelled.");
            }
        };
        var vm = new LocalAiViewModel(coordinator) { HasDownloadConsent = true };

        var install = vm.InstallCommand.ExecuteAsync(null);
        vm.CancelDownloadCommand.Execute(null);
        await install;

        Assert.Equal(LocalAiCoordinatorMessages.DownloadCancelled, vm.DownloadStatus);
        Assert.False(vm.IsDownloading);
    }

    [Fact]
    public async Task SendAddsTheTrimmedQuestionAndVirgilReply()
    {
        var coordinator = new StubCoordinator { Enabled = true };
        var vm = new LocalAiViewModel(coordinator) { QuestionText = "  Quel est le bilan ?  " };

        await vm.SendQuestionCommand.ExecuteAsync(null);

        Assert.Equal(["Quel est le bilan ?"], coordinator.Questions);
        Assert.Collection(vm.Messages,
            user => { Assert.True(user.IsUser); Assert.Equal("Quel est le bilan ?", user.Text); },
            virgil => { Assert.False(virgil.IsUser); Assert.Equal(StubCoordinator.Reply, virgil.Text); });
        Assert.True(vm.IsServerRunning);
    }

    [Theory]
    [InlineData(true, LocalAiAssistantService.EmptyQuestionMessage)]
    [InlineData(false, LocalAiCoordinatorMessages.QuestionTooLong)]
    public async Task InvalidQuestionsDoNotReachTheCoordinator(bool empty, string message)
    {
        var coordinator = new StubCoordinator { Enabled = true };
        var vm = new LocalAiViewModel(coordinator) { QuestionText = empty ? "  " : new string('q', 1_001) };

        await vm.SendQuestionCommand.ExecuteAsync(null);

        Assert.Empty(coordinator.Questions);
        Assert.Empty(vm.Messages);
        Assert.Equal(message, vm.StatusMessage);
    }

    [Fact]
    public async Task ShutdownStopsTheServerAndUpdatesState()
    {
        var coordinator = new StubCoordinator { Enabled = true, Running = true };
        var vm = new LocalAiViewModel(coordinator);

        await vm.ShutdownCommand.ExecuteAsync(null);

        Assert.Equal(1, coordinator.StopCalls);
        Assert.False(vm.IsServerRunning);
        Assert.Equal(LocalAiCoordinatorMessages.ServerStopped, vm.StatusMessage);
    }

    private sealed class StubCoordinator : ILocalAiCoordinator
    {
        public const string Reply = "Le rapport est disponible.";
        private bool _installed;
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public int InstallCalls { get; private set; }
        public int StopCalls { get; private set; }
        public List<string> Questions { get; } = [];
        public Func<IProgress<LocalAiDownloadProgress>?, CancellationToken, Task<LocalAiDownloadResult>>? Download { get; set; }

        public LocalAiStateSnapshot GetSnapshot() => new(Enabled, "models",
            new(LocalAiPrecheckStatus.Ready, true, LocalAiPrecheck.Ready, LocalAiPrecheck.LowRam),
            _installed, _installed, Running);

        public Task<LocalAiStateSnapshot> SetEnabledAsync(bool enabled, CancellationToken ct)
        {
            Enabled = enabled;
            return Task.FromResult(GetSnapshot());
        }

        public Task<LocalAiStateSnapshot> SetModelFolderAsync(string? folder, CancellationToken ct) =>
            Task.FromResult(GetSnapshot() with { ModelFolder = folder ?? "models" });

        public async Task<LocalAiDownloadResult> InstallAsync(bool explicitDownloadConsent,
            IProgress<LocalAiDownloadProgress>? progress, CancellationToken ct)
        {
            Assert.True(explicitDownloadConsent);
            InstallCalls++;
            var download = await Download!(progress, ct);
            _installed = download.Succeeded;
            return download;
        }

        public Task<LocalAiAssistantReply> AskAsync(string question, CancellationToken ct)
        {
            Questions.Add(question);
            Running = true;
            return Task.FromResult(new LocalAiAssistantReply(true, Reply, LocalAiServerFailure.None, LocalAiFilterReason.None));
        }

        public Task StopServerAsync(CancellationToken ct)
        {
            StopCalls++;
            Running = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
