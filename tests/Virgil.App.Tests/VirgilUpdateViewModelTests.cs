using System.Xml.Linq;
using Virgil.App.Services;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Releases;
using Virgil.Core.Settings;
using Xunit;

namespace Virgil.Tests;

public sealed class VirgilUpdateViewModelTests
{
    private const string Target = "2.0.0-beta";
    private const string Page = "https://github.com/bassetthomas-design/virgil-2.0/releases/tag/v" + Target;
    private const string Legacy = "Nouvelle version disponible : 2.0.0-beta — 01/01/1970. Ouvrez la page pour la récupérer vous-même.";
    private const string HashFailure = "Mise à jour refusée : l'empreinte SHA-256 du fichier téléchargé ne correspond pas à celle publiée. Fichier supprimé, rien n'a été lancé. La page de release reste disponible.";
    private const string Cancelled = "Téléchargement annulé. Fichier supprimé, rien n'a été lancé.";
    private const string ChecksumFailure = "Mise à jour impossible : empreinte SHA-256 publiée introuvable ou illisible. Rien n'a été lancé. La page de release reste disponible.";
    private static readonly VirgilRelease Release = new(SemanticVersion.Parse(Target)!, DateTimeOffset.UnixEpoch, new(Page));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task No_new_version_offers_no_update_and_never_downloads(int scenario)
    {
        var fixture = new Fixture();
        fixture.Source.Response = scenario switch
        {
            0 => new ReleaseSourceResult.Published([new(SemanticVersion.Parse("2.0.0-alpha")!, DateTimeOffset.UnixEpoch, new(Page))]),
            1 => new ReleaseSourceResult.Unavailable(ReleaseFailure.OfflineOrTimeout),
            _ => new ReleaseSourceResult.Published([])
        };
        using var vm = fixture.Create();
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.False(vm.IsUpdateOffered);
        Assert.True(vm.IsReleasePageOffered);
        Assert.False(vm.InstallUpdateCommand.CanExecute(null));
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task Startup_check_offers_update_but_never_downloads_or_launches()
    {
        var fixture = new Fixture();
        using var vm = fixture.Create();
        await vm.StartAsync();
        Assert.True(vm.IsUpdateOffered);
        Assert.False(vm.IsReleasePageOffered);
        Text("Nouvelle version disponible : 2.0.0-beta — 01/01/1970. « Mettre à jour » télécharge l'installateur et vérifie son empreinte SHA-256 avant de vous demander confirmation.", vm.Status);
        Assert.Empty(fixture.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Launch_happens_only_after_explicit_confirmation(bool close)
    {
        var fixture = new Fixture();
        fixture.Dialog.Close = close;
        using var vm = fixture.Create();
        var closed = 0;
        vm.CloseRequested += (_, _) => closed++;
        await Install(vm);
        Assert.Equal(new[] { "download", "confirm-install:" + Target, "recheck", "launch:" + fixture.Installer.FilePath, "confirm-close:" + Target }, fixture.Events);
        AssertLaunch(fixture.Installer.FilePath, Assert.Single(fixture.Runner.Launches));
        Assert.Equal(1, fixture.Installer.Disposed);
        Assert.Equal(0, fixture.Installer.Discarded);
        Assert.Equal(close ? 1 : 0, closed);
    }

    [Fact]
    public async Task Refused_confirmation_launches_nothing_and_discards_the_file()
    {
        var fixture = new Fixture();
        fixture.Dialog.Install = false;
        using var vm = fixture.Create();
        await Install(vm);
        Assert.Equal(new[] { "download", "confirm-install:" + Target }, fixture.Events);
        Assert.Empty(fixture.Runner.Launches);
        Assert.Equal(1, fixture.Installer.Discarded);
        Text("Installation non lancée : vous avez refusé. Fichier supprimé.", vm.Status);
        Assert.True(vm.IsUpdateOffered);
    }

    [Fact]
    public async Task Wrong_hash_launches_nothing_and_falls_back_to_release_page()
    {
        var fixture = new Fixture();
        fixture.Downloader.Response = new VirgilInstallerDownload.Failed(VirgilInstallerFailure.HashMismatch);
        using var vm = fixture.Create();
        await Install(vm);
        Assert.Equal(new[] { "download" }, fixture.Events);
        Fallback(vm, HashFailure);
        await vm.OpenReleaseCommand.ExecuteAsync(null);
        AssertLaunch(Page, Assert.Single(fixture.Runner.Launches));
    }

    [Theory]
    [InlineData(VirgilInstallerFailure.HostNotAllowed, "Mise à jour refusée : le téléchargement passait par un domaine non autorisé. Rien n'a été lancé. La page de release reste disponible.")]
    [InlineData(VirgilInstallerFailure.ChecksumMissing, ChecksumFailure)]
    [InlineData(VirgilInstallerFailure.ChecksumInvalid, ChecksumFailure)]
    [InlineData(VirgilInstallerFailure.OfflineOrTimeout, "Téléchargement impossible : hors ligne ou délai d'attente dépassé. Rien n'a été lancé. La page de release reste disponible.")]
    public async Task Unlisted_host_and_missing_checksum_launch_nothing(VirgilInstallerFailure reason, string status)
    {
        var fixture = new Fixture();
        fixture.Downloader.Response = new VirgilInstallerDownload.Failed(reason);
        using var vm = fixture.Create();
        await Install(vm);
        Assert.Equal(new[] { "download" }, fixture.Events);
        Assert.Empty(fixture.Runner.Launches);
        Fallback(vm, status);
    }

    [Fact]
    public async Task Cancel_during_download_launches_nothing()
    {
        var fixture = new Fixture();
        fixture.Downloader.Block = true;
        using var vm = fixture.Create();
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.True(vm.InstallUpdateCommand.CanExecute(null));
        var pending = vm.InstallUpdateCommand.ExecuteAsync(null);
        Assert.True(vm.IsDownloading);
        Assert.True(vm.CancelUpdateDownloadCommand.CanExecute(null));
        Assert.False(vm.CheckCommand.CanExecute(null));
        vm.CancelUpdateDownloadCommand.Execute(null);
        var finished = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(finished == pending, $"Attendu : téléchargement annulé sous cinq secondes. Observé : {pending.Status}.");
        await pending;
        Assert.True(fixture.Downloader.Token.IsCancellationRequested);
        Text(Cancelled, vm.Status);
        Assert.False(vm.IsDownloading);
        Assert.True(vm.IsUpdateOffered);
        Assert.Equal(new[] { "download" }, fixture.Events);
        Assert.Empty(fixture.Runner.Launches);
    }

    [Fact]
    public async Task File_changed_after_verification_is_never_launched()
    {
        var fixture = new Fixture();
        fixture.Installer.Matches = false;
        using var vm = fixture.Create();
        await Install(vm);
        Assert.Equal(new[] { "download", "confirm-install:" + Target, "recheck" }, fixture.Events);
        Assert.Empty(fixture.Runner.Launches);
        Assert.Equal(1, fixture.Installer.Discarded);
        Fallback(vm, "Mise à jour refusée : le fichier a changé depuis sa vérification. Fichier supprimé, rien n'a été lancé. La page de release reste disponible.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Launch_failure_discards_and_offers_release_page(bool throws)
    {
        var fixture = new Fixture();
        fixture.Runner.Throws = throws;
        fixture.Runner.Started = false;
        using var vm = fixture.Create();
        await Install(vm);
        Assert.Single(fixture.Runner.Launches);
        Assert.Equal(1, fixture.Installer.Discarded);
        Fallback(vm, "Impossible de lancer l'installateur. Fichier supprimé. La page de release reste disponible.");
    }

    [Fact]
    public async Task Without_downloader_or_dialog_update_is_never_offered()
    {
        var fixture = new Fixture();
        using var withoutBoth = new VirgilReleaseViewModel(fixture.Checker, fixture.Version, fixture.Settings, fixture.Runner);
        using var withoutDialog = new VirgilReleaseViewModel(fixture.Checker, fixture.Version, fixture.Settings, fixture.Runner, fixture.Downloader);
        foreach (var vm in new[] { withoutBoth, withoutDialog })
        {
            await vm.CheckCommand.ExecuteAsync(null);
            Assert.False(vm.IsUpdateOffered);
            Assert.False(vm.InstallUpdateCommand.CanExecute(null));
            Text(Legacy, vm.Status);
        }
    }

    [Fact]
    public void Release_banner_swaps_release_page_for_update_button()
    {
        var root = ReadView("Views/VirgilReleaseView.xaml");
        XNamespace presentation = root.Name.Namespace;
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        Assert.Equal(presentation + "UserControl", root.Name);
        var children = root.Elements().ToArray();
        Assert.Equal(new[] { "UserControl.Resources", "StackPanel" }, children.Select(element => element.Name.LocalName));
        var converter = Assert.Single(children[0].Elements());
        Assert.Equal(presentation + "BooleanToVisibilityConverter", converter.Name);
        Text("ReleaseVisibility", (string?)converter.Attribute(xaml + "Key"));
        Text("0", (string?)children[1].Attribute("Margin"));
        var rows = children[1].Elements().ToArray();
        Assert.Equal(new[] { "WrapPanel", "TextBlock", "WrapPanel", "TextBlock" }, rows.Select(element => element.Name.LocalName));
        var actions = rows[0].Elements().ToArray();
        Assert.Equal(new[] { "TextBlock", "Button", "Button", "Button", "Button" }, actions.Select(element => element.Name.LocalName));
        AssertButton(actions[2], "Mettre à jour", "InstallUpdateCommand", "IsUpdateOffered", "0,0,12,4");
        AssertButton(actions[3], "Annuler le téléchargement", "CancelUpdateDownloadCommand", "IsDownloading", "0,0,12,4");
        AssertButton(actions[4], "Ouvrir la page de release", "OpenReleaseCommand", "IsReleasePageOffered", "0,0,0,4");
        Assert.DoesNotContain(root.DescendantsAndSelf().Attributes(), a => a.Name.LocalName is "Name" or "Click" or "AutomationProperties.AutomationId");
    }

    [Fact]
    public async Task Existing_release_page_check_and_preference_paths_are_unchanged()
    {
        var fixture = new Fixture();
        using var vm = fixture.Create();
        await vm.CheckCommand.ExecuteAsync(null);
        await vm.OpenReleaseCommand.ExecuteAsync(null);
        AssertLaunch(Page, Assert.Single(fixture.Runner.Launches));
        Assert.Equal(new[] { "launch:" + Page }, fixture.Events);
        vm.CheckAtStartup = false;
        await vm.SavePreferenceCommand.ExecuteAsync(null);
        Assert.False(fixture.Settings.Current.CheckVirgilUpdatesAtStartup);
        var vmSource = Read("src/Virgil.App/ViewModels/VirgilReleaseViewModel.cs");
        foreach (var forbidden in new[] { "HttpClient", "File.", "Directory.", ".RunAsync(", "MessageBox", "Focus(", "Activate(", "System.Windows", "CancellationToken.None" })
            Assert.DoesNotContain(forbidden, vmSource, StringComparison.Ordinal);
        var releaseSource = Read("src/Virgil.Infrastructure/Releases/GitHubVirgilReleaseSource.cs");
        foreach (var forbidden in new[] { "browser_download_url", "digest", "File." })
            Assert.DoesNotContain(forbidden, releaseSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Update_never_starts_without_a_click_and_faces_are_untouched()
    {
        string[] updateDownloadFiles = [
            "src/Virgil.Core/Releases/VirgilInstallerUpdate.cs",
            "src/Virgil.Infrastructure/Releases/GitHubVirgilInstallerDownloader.cs",
            "src/Virgil.App/ViewModels/VirgilReleaseViewModel.cs"];
        var existingDownloads = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["src/Virgil.ElevatedHelper/IWindowsUpdateAgent.cs"] = "Task DownloadAsync(IReadOnlyList<IWindowsUpdateItem> updates);",
            ["src/Virgil.ElevatedHelper/ComWindowsUpdateAgent.cs"] = "public Task DownloadAsync(IReadOnlyList<IWindowsUpdateItem> updates)",
            ["src/Virgil.ElevatedHelper/UpdateMaintenanceRunner.cs"] = "try { await agent.DownloadAsync(updates).ConfigureAwait(false); }"
        };
        string[] commandFiles = ["src/Virgil.App/ViewModels/VirgilReleaseViewModel.cs", "src/Virgil.App/Views/VirgilReleaseView.xaml"];
        var repo = TestRepositoryRoot.FindRepositoryRoot();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(repo, "src"), "*", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(repo, file).Replace(Path.DirectorySeparatorChar, '/');
            if (path.Split('/').Any(part => part is "bin" or "obj")) continue;
            var content = File.ReadAllText(file).ReplaceLineEndings("\n");
            if (existingDownloads.TryGetValue(path, out var line))
                Assert.Equal(new[] { line }, content.Split('\n').Where(text => text.Contains("DownloadAsync(", StringComparison.Ordinal)).Select(text => text.Trim()));
            else if (!updateDownloadFiles.Contains(path, StringComparer.Ordinal))
                Assert.DoesNotContain("DownloadAsync(", content, StringComparison.Ordinal);
            if (!commandFiles.Contains(path, StringComparer.Ordinal))
                Assert.DoesNotContain("InstallUpdateCommand", content, StringComparison.Ordinal);
        }
        var safeUi = Read("tests/Virgil.UiTests/SafeUi.cs");
        Assert.DoesNotContain("Mettre à jour", safeUi, StringComparison.Ordinal);
        Assert.DoesNotContain("Annuler le téléchargement", safeUi, StringComparison.Ordinal);
        var faces = ReadView("MainWindow.xaml").Descendants().Where(element => element.Name.LocalName == "VirgilCoreControl").ToArray();
        Assert.Equal(3, faces.Length);
        Text("VirgilCore", (string?)faces[0].Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")));
        Assert.DoesNotContain(ReadView("Views/VirgilReleaseView.xaml").Descendants(), element => element.Name.LocalName == "VirgilCoreControl");
    }

    private static string Read(string path) => File.ReadAllText(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), path)).ReplaceLineEndings("\n");
    private static XElement ReadView(string path) => XElement.Parse(Read("src/Virgil.App/" + path));
    private static void Text(string expected, string? actual) => Assert.Equal(expected.ReplaceLineEndings("\n"), actual?.ReplaceLineEndings("\n"));

    private static void AssertButton(XElement button, string label, string command, string visibility, string margin)
    {
        Text("{StaticResource VirgilSecondaryButton}", (string?)button.Attribute("Style"));
        Text(label, (string?)button.Attribute("Content"));
        Text("{Binding " + command + "}", (string?)button.Attribute("Command"));
        Text("{Binding " + visibility + ", Converter={StaticResource ReleaseVisibility}}", (string?)button.Attribute("Visibility"));
        Text(margin, (string?)button.Attribute("Margin"));
    }

    private static async Task Install(VirgilReleaseViewModel vm)
    {
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.True(vm.InstallUpdateCommand.CanExecute(null));
        await vm.InstallUpdateCommand.ExecuteAsync(null);
    }

    private static void Fallback(VirgilReleaseViewModel vm, string status)
    {
        Text(status, vm.Status);
        Assert.False(vm.IsUpdateOffered);
        Assert.True(vm.IsReleasePageOffered);
    }

    private static void AssertLaunch(string path, ProcessLaunchRequest launch)
    {
        Text(path, launch.FileName);
        Assert.True(launch.UseShellExecute);
        Assert.Empty(launch.Arguments);
        Assert.Null(launch.RawArguments);
        Assert.Null(launch.Verb);
        Assert.False(launch.WaitForExit);
    }

    private sealed class Fixture
    {
        public Settings Settings { get; } = new();
        public Source Source { get; } = new();
        public ApplicationVersionService Version { get; } = new(new VersionSource());
        public VirgilReleaseChecker Checker => new(Source, Version, Settings, TimeProvider.System);
        public List<string> Events { get; } = [];
        public Downloader Downloader { get; }
        public Installer Installer { get; }
        public Dialog Dialog { get; }
        public Runner Runner { get; }

        public Fixture()
        {
            Installer = new(Events);
            Downloader = new(Events, new VirgilInstallerDownload.Verified(Installer));
            Dialog = new(Events);
            Runner = new(Events);
        }

        public VirgilReleaseViewModel Create() => new(Checker, Version, Settings, Runner, Downloader, Dialog);
    }

    private sealed class Settings : ISettingsService
    {
        public VirgilSettings Current { get; private set; } = new();
        public Task SaveAsync(VirgilSettings settings, CancellationToken ct) { Current = settings; return Task.CompletedTask; }
    }

    private sealed class VersionSource : IApplicationVersionSource
    {
        public string ReadInformationalVersion() => "2.0.0-alpha";
    }

    private sealed class Source : IVirgilReleaseSource
    {
        public ReleaseSourceResult Response { get; set; } = new ReleaseSourceResult.Published([Release]);
        public Task<ReleaseSourceResult> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Response);
    }

    private sealed class Downloader(List<string> events, VirgilInstallerDownload response) : IVirgilInstallerDownloader
    {
        public bool Block { get; set; }
        public CancellationToken Token { get; private set; }
        public VirgilInstallerDownload Response { get; set; } = response;

        public async Task<VirgilInstallerDownload> DownloadAsync(VirgilInstallerPlan plan, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            events.Add("download");
            Token = cancellationToken;
            if (!Block) return Response;
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException) { }
            return new VirgilInstallerDownload.Failed(VirgilInstallerFailure.Cancelled);
        }
    }

    private sealed class Installer(List<string> events) : IVerifiedInstaller
    {
        public SemanticVersion Version => Release.Version;
        public string FilePath => "virgil-factice.exe";
        public string Sha256 => new('0', 64);
        public bool Matches { get; set; } = true;
        public int Discarded { get; private set; }
        public int Disposed { get; private set; }
        public bool Recheck() { events.Add("recheck"); return Matches; }
        public void Discard() => Discarded++;
        public void Dispose() => Disposed++;
    }

    private sealed class Dialog(List<string> events) : IVirgilUpdateDialog
    {
        public bool Install { get; set; } = true;
        public bool Close { get; set; }
        public bool ConfirmInstall(string version) { events.Add("confirm-install:" + version); return Install; }
        public bool ConfirmClose(string version) { events.Add("confirm-close:" + version); return Close; }
    }

    private sealed class Runner(List<string> events) : IProcessRunner
    {
        public List<ProcessLaunchRequest> Launches { get; } = [];
        public bool Started { get; set; } = true;
        public bool Throws { get; set; }
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken ct) => throw new InvalidOperationException();

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken ct)
        {
            Launches.Add(request);
            events.Add("launch:" + request.FileName);
            if (Throws) throw new InvalidOperationException();
            return Task.FromResult(new ProcessLaunchResult(Started, null));
        }
    }
}
