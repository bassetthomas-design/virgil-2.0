using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class FrozenUpdateTests
{
    private sealed class Fake(params string[] output) : IProcessRunner
    {
        public List<ProcessRunRequest> Runs { get; } = [];
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            Runs.Add(request);
            return Task.FromResult(new ProcessRunResult(0, output[Runs.Count - 1], ""));
        }
        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Aucun lancement réel.");
    }

    [Theory]
    [InlineData("Skipping Microsoft.PowerShell as available upgrades use a different install technology", "7.6.11.0", false)]
    [InlineData("0x8A15008E", "7.7.1.0", false)]
    [InlineData("Failed to update source: winget", "7.7.1.0", false)]
    [InlineData("", "7.6.11.0", false)]
    [InlineData("", "", false)]
    [InlineData("", "7.7.1.0", true)]
    public async Task Exit_zero_needs_exact_evidence(string output, string after, bool success)
    {
        static string Table(string version) => "Name   Id                     Version\n-----------------------------------\nPS     Microsoft.PowerShell   " + version;
        var runner = new Fake(Table("7.6.11.0"), output, Table(after));
        var app = new UpdateItem { Id = "Microsoft.PowerShell", SourceName = "winget", Scope = "machine",
            InstalledVersion = "7.6.11.0", AvailableVersion = "7.7.1.0" };
        var evidence = await WingetEvidence.RunAsync(runner, new(runner), "winget.exe", app, new(), default);
        Assert.Equal(success, evidence.Success);
        Assert.Contains("7.6.11.0 →", evidence.Message);
        if (output.StartsWith("Skipping")) Assert.Contains("MSI/MSIX", evidence.Message);
        Assert.Equal(new[] { "list", "upgrade", "list" }, runner.Runs.Select(r => r.Arguments[0]));
        Assert.All(runner.Runs, run =>
        {
            foreach (var arg in new[] { "--exact", app.Id, "--source", "winget", "--scope", "machine" }) Assert.Contains(arg, run.Arguments);
            Assert.DoesNotContain(run.Arguments, arg => arg is "--all" or "--force" or "--include-pinned" or "--include-unknown");
        });
    }

    [Theory]
    [InlineData("No applicable upgrade found.", true)]
    [InlineData("", false)]
    [InlineData("Failed to update source: winget\nNo applicable upgrade found.", false)]
    public async Task Empty_catalog_needs_a_fresh_complete_read(string output, bool complete)
    {
        var runner = new Fake("v1.30.0", "VIRGIL_MODULE_MISSING", output);
        var scan = new WingetUpdateScanService(new(runner, ["winget.exe"]), runner, new(), new(new EmptyPendingRebootProbe()), new(runner));
        var report = await scan.ScanAsync(UpdateScanRequest.DeepPreview with { IncludeDriverInventory = false }, null, default);
        Assert.Empty(report.Items);
        Assert.Equal(complete, report.Errors.Count == 0);
    }

    [Fact, Trait("Category", "Windows")]
    public void Steam_without_uninstall_record_requires_verified_local_path()
    {
        const string exe = @"C:\Games\Nouveau dossier\steam.exe";
        var value = SteamWindowsReadAccess.UriExecutable($"\"{exe}\" -- \"%1\"");
        Assert.Equal(exe, SteamWindowsReadAccess.Resolve([null, @"\\host\steam.exe", value], new(_ => true, p => p == exe)));
        Assert.Null(SteamWindowsReadAccess.Resolve([value], new(_ => true, _ => false)));
        Assert.Null(SteamWindowsReadAccess.UriExecutable($"\"{exe}\" -extra \"%1\""));
        Assert.Equal("42", Assert.Single(new SteamInventoryReader(new Files()).Read()).Id);
    }

    private sealed class LauncherBackend : IUpdateSequenceBackend, ILauncherShutdownBackend
    {
        public List<string> Events { get; } = [];
        public Task<LauncherSnapshot> ReadAsync(string name, CancellationToken token)
        {
            Events.Add("read:" + name);
            return Task.FromResult(new LauncherSnapshot(true, [], ["games"]));
        }
        public Task CloseAsync(string executable, bool force, CancellationToken token)
        {
            Events.Add("close:" + executable);
            return Task.CompletedTask;
        }
        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token)
        {
            Events.Add("install:" + step.Id);
            return Task.FromResult(new UpdateSequenceStepResult(step, true, false, "Simulé"));
        }
    }

    [Theory, Trait("Category", "Safety")]
    [InlineData("Epic Games Launcher", "Epic Games")]
    [InlineData("Uplay", "Ubisoft Connect")]
    [InlineData("EA Desktop", "EA app")]
    [InlineData("Blizzard Battle.net", "Battle.net")]
    [InlineData("WeGame", "WeGame")]
    public async Task Launcher_selection_and_exact_effect_are_both_bound_to_consent(string name, string launcher)
    {
        var backend = new LauncherBackend();
        var authority = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, authority, launcherShutdown: new(backend, TimeProvider.System));
        var app = new UpdateItem { Id = "Client.Test", Name = name, InstalledVersion = "1.0", AvailableVersion = "2.0" };
        var package = new UpdateSequenceStep(app.Id, name, UpdateComponent.Winget, app);
        var choice = new UpdateSequenceStep(launcher, launcher, UpdateComponent.Launcher);
        var consent = new ConfirmationConsent(ConfirmationLevel.Reinforced, null);
        var both = new[] { choice, package };
        var preview = service.CreatePreview(both);
        var executable = LauncherCatalog.Executables[launcher];
        var effect = Assert.Single(preview.Effects, e => e.Contains(executable));
        Assert.Contains(app.Id, effect);
        foreach (var selection in new[] { new[] { package }, new[] { choice },
            new[] { choice with { InformationOnly = true }, package }, new[] { choice with { Id = "other" }, package } })
        {
            var reduced = service.CreatePreview(selection);
            Assert.DoesNotContain(effect, reduced.Effects);
            var plan = authority.Issue(reduced, consent);
            Assert.True((await service.ExecuteAsync(both, plan, null, default)).WasRefused);
            Assert.False((await service.ExecuteAsync(selection, plan, null, default)).WasRefused);
            Assert.Empty(backend.Events);
        }
        foreach (var selection in new[] { both, [package with { IsSingleItem = true }],
            [choice with { IsSingleItem = true, Application = app }] })
        {
            var exact = service.CreatePreview(selection);
            Assert.Contains(effect, exact.Effects);
            var missing = exact with { Effects = exact.Effects.Except([effect]).ToArray() };
            Assert.True((await service.ExecuteAsync(selection, authority.Issue(missing, consent), null, default)).WasRefused);
            Assert.True((await service.ExecuteAsync(selection, null, null, default)).WasRefused);
            Assert.Empty(backend.Events);
        }
    }

    [Fact, Trait("Category", "Safety")]
    public async Task Unexpected_launcher_identity_or_WinGet_Steam_without_session_cannot_close_anything()
    {
        var backend = new LauncherBackend();
        var authority = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, authority, launcherShutdown: new(backend, TimeProvider.System));
        var app = new UpdateItem { Id = "Valve.Steam", Name = "Steam", AvailableVersion = "2.0" };
        UpdateSequenceStep[] targets = [new(app.Id, app.Name, UpdateComponent.Winget, app),
            new("Epic Games", "Epic Games", UpdateComponent.Launcher, app),
            new("Steam", "Steam", UpdateComponent.Launcher, app with { Name = "Epic Games" })];
        foreach (var target in targets)
        {
            var selection = new[] { target with { IsSingleItem = true } };
            var plan = authority.Issue(service.CreatePreview(selection), new(ConfirmationLevel.Reinforced, null));
            var result = await service.ExecuteAsync(selection, plan, null, default);
            Assert.DoesNotContain(result.Steps, r => r.Step.Id == target.Id && r.Succeeded);
            Assert.Empty(backend.Events);
        }
    }

    private sealed class Files : ISteamReadAccess
    {
        public string ReadExecutablePath() => @"C:\Games\Nouveau dossier\steam.exe";
        public bool FileExists(string path) => true;
        public bool ReadHasActiveUser() => false;
        public string ReadText(string path) => path.EndsWith(".vdf") ? "\"libraryfolders\" { \"1\" { \"path\" \"D:\\\\Other\" } }"
            : "\"AppState\" { \"appid\" \"42\" \"name\" \"Game\" \"StateFlags\" \"4\" \"buildid\" \"17\" }";
        public IReadOnlyList<string> EnumerateManifests(string directory) =>
            directory == @"D:\Other\steamapps" ? [Path.Combine(directory, "appmanifest_42.acf")] : [];
    }

    [Fact]
    public async Task Store_is_not_the_library_and_only_reads_current_user()
    {
        var runner = new Fake("{}");
        var store = new StoreWindowsClient(runner);
        Assert.False((await store.SearchAsync(default)).Supported);
        Assert.False((await store.StartAsync(new("id", "family", "example", "1"), default)).Accepted);
        var script = Assert.Single(runner.Runs).Arguments.Last();
        Assert.Contains("Get-AppxPackage", script);
        Assert.DoesNotContain("InstallControl", script);
        Assert.DoesNotContain("AllUsers", script);
    }

    [Fact]
    public async Task Defender_current_signatures_do_not_prove_platform_or_engine()
    {
        var runner = new Fake("{\"Signature\":\"1.2\",\"Engine\":\"2.3\",\"Platform\":\"3.4\",\"Current\":true}");
        var result = await new WindowsUpdateSequenceBackend(runner, null!, null!, () => "").VerifyAsync(UpdateComponent.Defender, default);
        Assert.True(result.IsCurrent);
        Assert.Contains("2.3", result.Detail);
        Assert.Contains("3.4", result.Detail);
        Assert.Contains("à vérifier", result.Detail);
        Assert.Contains("Get-MpComputerStatus", Assert.Single(runner.Runs).Arguments.Last());
    }

    [Fact]
    public async Task Busy_WanGP_blocks_and_optional_targets_are_never_default()
    {
        var runner = new Fake("\"busy\"");
        var backend = new WindowsUpdateSequenceBackend(runner, null!, null!, () => "");
        Assert.Contains("WanGP", await backend.BlockReasonAsync(default));
        var driver = new WindowsOffer("id", "GPU", true, false, true, false);
        Assert.True(driver.Step("WU").RequiresOptIn);
        Assert.True((driver with { Firmware = true }).Step("WU").IsInformational);
        Assert.False(DriverOfficialPackageCatalog.CanInstall(new(new() { Id = DriverOfficialPackageCatalog.AmdCloud }, true, "")));
    }
}
