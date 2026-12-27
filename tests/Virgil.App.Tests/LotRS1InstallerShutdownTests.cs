using Microsoft.Extensions.DependencyInjection;
using Virgil.App.Hosting;
using Virgil.App.Services;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Releases;
using Virgil.Core.Settings;
using Virgil.Infrastructure.Storage;
using Xunit;

namespace Virgil.Tests;

[Trait("Category", "Windows")]
public sealed class LotRS1InstallerShutdownTests
{
    private const string Blocked = "Une opération Virgil est en cours. L'arrêt du PC est bloqué.";
    private static readonly VirgilRelease Release = new(SemanticVersion.Parse("2.0.0-beta")!, DateTimeOffset.UnixEpoch,
        new Uri("https://github.com/bassetthomas-design/virgil-2.0/releases/tag/v2.0.0-beta"));

    [Theory]
    [InlineData("exit")]
    [InlineData("failure")]
    [InlineData("cancel")]
    public async Task CompositionBlocksEachInstallPhaseAndTheChildAfterTheCommandReturns(string ending)
    {
        var stub = new UpdateStub();
        await using var provider = Build(stub);
        var update = provider.GetRequiredService<VirgilReleaseViewModel>();
        var resources = provider.GetRequiredService<ResourcesViewModel>();
        var launcher = new TaskCompletionSource();
        var child = new TaskCompletionSource();
        var completion = Task.WhenAll(launcher.Task, child.Task);
        var confirmations = 0;
        var observed = new List<string>();
        resources.ShutdownConfirmationRequested += () => { confirmations++; return true; };

        bool CheckPhase(string phase)
        {
            observed.Add(phase);
            Assert.False(update.IsDownloading);
            AssertBlocked(resources, stub);
            Assert.Equal(0, confirmations);
            return true;
        }

        stub.Confirm = () => CheckPhase("confirm");
        stub.RecheckFile = () => CheckPhase("verify");
        stub.StartInstaller = () =>
        {
            CheckPhase("launch");
            return new(true, null) { InstallerCompletion = completion };
        };
        stub.BeforeKeepingVirgilOpen = () => CheckPhase("keep open");

        await update.CheckCommand.ExecuteAsync(null);
        await update.InstallUpdateCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(new[] { "confirm", "verify", "launch", "keep open" }, observed);
        Assert.False(update.InstallUpdateCommand.IsRunning);
        Assert.False(update.IsDownloading);
        Assert.False(completion.IsCompleted);
        var request = Assert.Single(stub.InstallerRequests);
        Assert.True(request.TrackInstallerLifetime);
        Assert.False(request.WaitForExit);
        AssertBlocked(resources, stub);

        launcher.SetResult();
        AssertBlocked(resources, stub);
        Assert.Equal(0, confirmations);

        switch (ending)
        {
            case "failure": child.SetException(new InvalidOperationException()); break;
            case "cancel": child.SetCanceled(); break;
            default: child.SetResult(); break;
        }
        await completion.ContinueWith(task => { _ = task.Exception; }, TaskScheduler.Default);
        Assert.False(update.IsUpdateInProgress);
        await resources.ShutdownComputerCommand.ExecuteAsync(null);
        Assert.Equal(1, confirmations);
        Assert.Equal(1, stub.ShutdownRequests);
    }

    [Theory]
    [InlineData("download failed")]
    [InlineData("download cancelled")]
    [InlineData("refused")]
    [InlineData("changed")]
    [InlineData("launch failed")]
    [InlineData("UAC refused")]
    [InlineData("launch threw")]
    [InlineData("verification threw")]
    public async Task CompositionAllowsShutdownAfterAnAbortedUpdate(string ending)
    {
        var stub = new UpdateStub();
        await using var provider = Build(stub);
        var update = provider.GetRequiredService<VirgilReleaseViewModel>();
        var resources = provider.GetRequiredService<ResourcesViewModel>();
        var download = new TaskCompletionSource<VirgilInstallerDownload>(TaskCreationOptions.RunContinuationsAsynchronously);
        stub.Fetch = () => download.Task;
        stub.Confirm = () => ending != "refused";
        stub.RecheckFile = () => ending == "verification threw" ? throw new InvalidOperationException() : ending != "changed";
        stub.StartInstaller = () => ending == "launch threw" ? throw new InvalidOperationException()
            : new(false, null, ending == "UAC refused" ? "1223" : "test");
        resources.ShutdownConfirmationRequested += () => true;

        await update.CheckCommand.ExecuteAsync(null);
        var install = update.InstallUpdateCommand.ExecuteAsync(null);
        Assert.True(update.IsDownloading);
        AssertBlocked(resources, stub);
        download.SetResult(ending switch
        {
            "download failed" => new VirgilInstallerDownload.Failed(VirgilInstallerFailure.HashMismatch),
            "download cancelled" => new VirgilInstallerDownload.Failed(VirgilInstallerFailure.Cancelled),
            _ => new VirgilInstallerDownload.Verified(stub)
        });

        if (ending == "verification threw")
            await Assert.ThrowsAsync<InvalidOperationException>(() => install);
        else
            await install;

        Assert.False(update.IsUpdateInProgress);
        await resources.ShutdownComputerCommand.ExecuteAsync(null);
        Assert.Equal(1, stub.ShutdownRequests);
    }

    private static void AssertBlocked(ResourcesViewModel resources, UpdateStub stub)
    {
        Assert.True(resources.ShutdownComputerCommand.ExecuteAsync(null).IsCompletedSuccessfully);
        Assert.Equal(Blocked, resources.StatusText);
        Assert.Equal(0, stub.ShutdownRequests);
    }

    private static ServiceProvider Build(UpdateStub stub)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var services = new ServiceCollection().AddVirgilServices().AddVirgilViews();
        services.AddSingleton(new VirgilPaths(root, root));
        services.AddSingleton<VirgilReleaseChecker>();
        services.AddSingleton<ISettingsService>(stub);
        services.AddSingleton<IApplicationVersionSource>(stub);
        services.AddSingleton<IVirgilReleaseSource>(stub);
        services.AddSingleton<IVirgilInstallerDownloader>(stub);
        services.AddSingleton<IVirgilUpdateDialog>(stub);
        services.AddSingleton<IProcessRunner>(stub);
        return services.BuildServiceProvider();
    }

    private sealed class UpdateStub : ISettingsService, IApplicationVersionSource, IVirgilReleaseSource,
        IVirgilInstallerDownloader, IVerifiedInstaller, IVirgilUpdateDialog, IProcessRunner
    {
        public VirgilSettings Current { get; private set; } = new();
        public string ReadInformationalVersion() => "2.0.0-alpha";
        public Task SaveAsync(VirgilSettings settings, CancellationToken ct) { Current = settings; return Task.CompletedTask; }
        public Task<ReleaseSourceResult> ReadAsync(CancellationToken ct) =>
            Task.FromResult<ReleaseSourceResult>(new ReleaseSourceResult.Published([Release]));

        public string FilePath => "virgil-factice.exe";
        public SemanticVersion Version => Release.Version;
        public string Sha256 => new('0', 64);
        public Func<Task<VirgilInstallerDownload>>? Fetch { get; set; }
        public Func<bool> RecheckFile { get; set; } = () => true;
        public Func<bool> Confirm { get; set; } = () => true;
        public Action? BeforeKeepingVirgilOpen { get; set; }
        public Func<ProcessLaunchResult> StartInstaller { get; set; } = () => throw new InvalidOperationException();
        public List<ProcessLaunchRequest> InstallerRequests { get; } = [];
        public int ShutdownRequests { get; private set; }

        public Task<VirgilInstallerDownload> DownloadAsync(VirgilInstallerPlan plan, IProgress<int>? progress, CancellationToken ct) =>
            Fetch?.Invoke() ?? Task.FromResult<VirgilInstallerDownload>(new VirgilInstallerDownload.Verified(this));
        public bool Recheck() => RecheckFile();
        public void Discard() { }
        public void Dispose() { }
        public bool ConfirmInstall(string version) => Confirm();
        public bool ConfirmClose(string version)
        {
            BeforeKeepingVirgilOpen?.Invoke();
            return false;
        }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken ct) => throw new NotSupportedException();

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken ct)
        {
            if (request.FileName == FilePath)
            {
                InstallerRequests.Add(request);
                return Task.FromResult(StartInstaller());
            }
            Assert.Equal("shutdown.exe", Path.GetFileName(request.FileName), ignoreCase: true);
            ShutdownRequests++;
            return Task.FromResult(new ProcessLaunchResult(true, 0));
        }
    }
}
