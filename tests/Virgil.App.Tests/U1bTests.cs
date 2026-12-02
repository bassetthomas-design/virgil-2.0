using System.ComponentModel;
using System.IO;
using System.Net.Http;
using Virgil.App.Services;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Releases;
using Virgil.Core.Settings;
using Xunit;

namespace Virgil.Tests;

public sealed class U1bTests
{
    private const string Target = "2.0.0-beta";
    private const string Page = "https://github.com/bassetthomas-design/virgil-2.0/releases/tag/v" + Target;
    private const string Cancelled = "Téléchargement annulé. Fichier supprimé, rien n'a été lancé.";
    private const string ElevationError = "Élévation refusée par l’utilisateur (UAC 1223).";
    private static readonly VirgilRelease Release = new(SemanticVersion.Parse(Target)!, DateTimeOffset.UnixEpoch, new(Page));

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(InvalidOperationException))]
    public async Task Unexpected_download_exception_shows_french_message_and_does_not_launch(Type exceptionType)
    {
        var fixture = new Fixture();
        fixture.Downloader.Exception = (Exception)Activator.CreateInstance(exceptionType)!;
        using var vm = await fixture.CheckAsync();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;

        await vm.InstallUpdateCommand.ExecuteAsync(null);

        AssertText("La mise à jour n'a pas pu être téléchargée. Rien n'a été lancé. La page de release reste disponible.", vm.Status);
        Assert.False(vm.IsUpdateOffered);
        Assert.True(vm.IsReleasePageOffered);
        Assert.False(vm.IsDownloading);
        Assert.True(vm.CheckCommand.CanExecute(null));
        Assert.True(vm.OpenReleaseCommand.CanExecute(null));
        Assert.Empty(fixture.Runner.Launches);
        Assert.Equal(0, closed);
        Assert.Equal(0, fixture.Dialog.InstallCalls);
        Assert.Equal(0, fixture.Dialog.CloseCalls);

        await vm.OpenReleaseCommand.ExecuteAsync(null);

        AssertLaunch(Page, Assert.Single(fixture.Runner.Launches));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Administrator_elevation_refused_shows_dedicated_message_and_does_not_close(bool throws)
    {
        var fixture = new Fixture();
        fixture.Dialog.Close = true;
        fixture.Runner.Response = new ProcessLaunchResult(false, null, ElevationError);
        if (throws)
            fixture.Runner.Exception = new Win32Exception(1223);
        using var vm = await fixture.CheckAsync();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;

        await vm.InstallUpdateCommand.ExecuteAsync(null);

        AssertText("Installation annulée : l'autorisation administrateur a été refusée. Virgil reste ouvert.", vm.Status);
        Assert.False(vm.IsUpdateOffered);
        Assert.True(vm.IsReleasePageOffered);
        Assert.Equal(1, fixture.Dialog.InstallCalls);
        Assert.Equal(1, fixture.Installer.Rechecks);
        Assert.Equal(1, fixture.Installer.Discarded);
        Assert.Equal(0, fixture.Installer.Disposed);
        AssertLaunch(fixture.Installer.FilePath, Assert.Single(fixture.Runner.Launches));
        Assert.Equal(0, fixture.Dialog.CloseCalls);
        Assert.Equal(0, closed);
    }

    [Fact]
    public async Task Cancel_during_download_is_unchanged()
    {
        var fixture = new Fixture();
        fixture.Downloader.WaitForCancellation = true;
        using var vm = await fixture.CheckAsync();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;

        var pending = vm.InstallUpdateCommand.ExecuteAsync(null);
        Assert.True(vm.IsDownloading);
        Assert.True(vm.CancelUpdateDownloadCommand.CanExecute(null));
        Assert.False(vm.CheckCommand.CanExecute(null));

        vm.CancelUpdateDownloadCommand.Execute(null);

        var finished = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(finished == pending, $"Attendu : téléchargement annulé sous cinq secondes. Observé : {pending.Status}.");
        await pending;
        Assert.True(fixture.Downloader.Token.IsCancellationRequested);
        AssertText(Cancelled, vm.Status);
        Assert.False(vm.IsDownloading);
        Assert.True(vm.IsUpdateOffered);
        Assert.Equal(0, fixture.Dialog.InstallCalls);
        Assert.Equal(0, fixture.Dialog.CloseCalls);
        Assert.Empty(fixture.Runner.Launches);
        Assert.Equal(0, closed);
    }

    [Fact]
    public void Existing_u1_failure_and_source_guards_remain()
    {
        var source = Read("src/Virgil.App/ViewModels/VirgilReleaseViewModel.cs");
        string[] messages =
        [
            "Mise à jour refusée : l'empreinte SHA-256 du fichier téléchargé ne correspond pas à celle publiée. Fichier supprimé, rien n'a été lancé. La page de release reste disponible.",
            Cancelled,
            "Impossible de lancer l'installateur. Fichier supprimé. La page de release reste disponible."
        ];
        foreach (var message in messages)
            Assert.Contains(message.ReplaceLineEndings("\n"), source, StringComparison.Ordinal);

        string[] forbidden =
        [
            "HttpClient", "File.", "Directory.", ".RunAsync(", "MessageBox", "Focus(",
            "Activate(", "System.Windows", "CancellationToken.None"
        ];
        foreach (var fragment in forbidden)
            Assert.DoesNotContain(fragment.ReplaceLineEndings("\n"), source, StringComparison.Ordinal);
    }

    [Fact]
    public void Downloader_dialog_runner_and_view_are_untouched()
    {
        AssertSourceContains("src/Virgil.Infrastructure/Processes/ProcessRunner.cs", "NativeErrorCode: 1223", ElevationError);
        AssertSourceContains("src/Virgil.App/Services/VirgilUpdateDialogService.cs", "ConfirmInstall", "ConfirmClose");
        AssertSourceContains("src/Virgil.Infrastructure/Releases/GitHubVirgilInstallerDownloader.cs",
            "DownloadAsync", "catch (OperationCanceledException)");
        AssertSourceContains("src/Virgil.App/Views/VirgilReleaseView.xaml",
            "Command=\"{Binding InstallUpdateCommand}\"", "Mettre à jour");
    }

    private static string Read(string path) =>
        File.ReadAllText(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), path)).ReplaceLineEndings("\n");

    private static void AssertSourceContains(string path, params string[] fragments)
    {
        var source = Read(path);
        foreach (var fragment in fragments)
            Assert.Contains(fragment.ReplaceLineEndings("\n"), source, StringComparison.Ordinal);
    }

    private static void AssertText(string expected, string actual) =>
        Assert.Equal(expected.ReplaceLineEndings("\n"), actual.ReplaceLineEndings("\n"));

    private static void AssertLaunch(string path, ProcessLaunchRequest launch)
    {
        AssertText(path, launch.FileName);
        Assert.True(launch.UseShellExecute);
        Assert.Empty(launch.Arguments);
        Assert.Null(launch.RawArguments);
        Assert.Null(launch.Verb);
        Assert.False(launch.WaitForExit);
    }

    private sealed class Fixture
    {
        public Installer Installer { get; } = new();
        public Downloader Downloader { get; }
        public Dialog Dialog { get; } = new();
        public Runner Runner { get; } = new();

        public Fixture() => Downloader = new(new VirgilInstallerDownload.Verified(Installer));

        public async Task<VirgilReleaseViewModel> CheckAsync()
        {
            var version = new ApplicationVersionService(new VersionSource());
            var settings = new Settings();
            var checker = new VirgilReleaseChecker(new Source(), version, settings, TimeProvider.System);
            var vm = new VirgilReleaseViewModel(checker, version, settings, Runner, Downloader, Dialog);
            await vm.CheckCommand.ExecuteAsync(null);
            Assert.True(vm.InstallUpdateCommand.CanExecute(null));
            return vm;
        }
    }

    private sealed class Settings : ISettingsService
    {
        public VirgilSettings Current { get; private set; } = new();

        public Task SaveAsync(VirgilSettings settings, CancellationToken ct)
        {
            Current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class VersionSource : IApplicationVersionSource
    {
        public string ReadInformationalVersion() => "2.0.0-alpha";
    }

    private sealed class Source : IVirgilReleaseSource
    {
        public Task<ReleaseSourceResult> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<ReleaseSourceResult>(new ReleaseSourceResult.Published([Release]));
    }

    private sealed class Downloader(VirgilInstallerDownload response) : IVirgilInstallerDownloader
    {
        public VirgilInstallerDownload Response { get; set; } = response;
        public Exception? Exception { get; set; }
        public bool WaitForCancellation { get; set; }
        public CancellationToken Token { get; private set; }

        public async Task<VirgilInstallerDownload> DownloadAsync(VirgilInstallerPlan plan, IProgress<int>? progress,
            CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            if (Exception is { } exception) throw exception;
            if (!WaitForCancellation) return Response;
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException) { }
            return new VirgilInstallerDownload.Failed(VirgilInstallerFailure.Cancelled);
        }
    }

    private sealed class Installer : IVerifiedInstaller
    {
        public SemanticVersion Version => Release.Version;
        public string FilePath => "virgil-factice.exe";
        public string Sha256 => new('0', 64);
        public int Rechecks { get; private set; }
        public int Discarded { get; private set; }
        public int Disposed { get; private set; }
        public bool Recheck()
        {
            Rechecks++;
            return true;
        }

        public void Discard() => Discarded++;
        public void Dispose() => Disposed++;
    }

    private sealed class Dialog : IVirgilUpdateDialog
    {
        public bool Install { get; set; } = true;
        public bool Close { get; set; }
        public int InstallCalls { get; private set; }
        public int CloseCalls { get; private set; }

        public bool ConfirmInstall(string version)
        {
            InstallCalls++;
            return Install;
        }

        public bool ConfirmClose(string version)
        {
            CloseCalls++;
            return Close;
        }
    }

    private sealed class Runner : IProcessRunner
    {
        public List<ProcessLaunchRequest> Launches { get; } = [];
        public ProcessLaunchResult Response { get; set; } = new(true, null);
        public Exception? Exception { get; set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken ct) =>
            throw new InvalidOperationException();

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken ct)
        {
            Launches.Add(request);
            return Exception is { } exception ? Task.FromException<ProcessLaunchResult>(exception) : Task.FromResult(Response);
        }
    }
}
