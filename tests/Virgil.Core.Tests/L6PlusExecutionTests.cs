using System.Text.Json;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Interventions;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class L6PlusExecutionTests
{
    [Fact, Trait("Category", "Safety"), Trait("Category", "Windows")]
    public async Task Store_unavailable_is_informational_not_a_failed_step()
    {
        using var f = new Fixture();
        f.Store.Status = "UNAVAILABLE";
        var result = await RunStoreSequence(f);
        Assert.False(result.HasFailures);
        Assert.Equal("Séquence terminée.", result.Message);
        Assert.Equal(1, result.SuccessfulCount);
        Assert.DoesNotContain(result.Steps, step => step.Step.Component == UpdateComponent.Store);
        Assert.Equal(0, f.Store.Starts);
    }

    [Fact, Trait("Category", "Safety"), Trait("Category", "Windows")]
    public async Task Store_unavailable_does_not_hide_a_real_failure()
    {
        using var f = new Fixture();
        f.Store.Status = "UNAVAILABLE";
        f.Launcher.FailSoftware = true;
        var result = await RunStoreSequence(f);
        Assert.True(result.HasFailures);
        Assert.Contains(f.Launcher.Requests, r => r.UpdateIdentity == "software:" + SoftwareId);
        Assert.Equal("Séquence terminée avec erreurs ; consultez les étapes.", result.Message);
        Assert.Equal(0, result.SuccessfulCount);
        Assert.DoesNotContain(result.Steps, step => step.Step.Component == UpdateComponent.Store);
        AssertUnavailable(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Windows), false);
    }

    [Theory, Trait("Category", "Safety"), Trait("Category", "Windows")]
    [InlineData("FAILED")]
    [InlineData("CANCELLED")]
    public async Task Store_unavailable_with_a_real_store_failure_remains_failed(string status)
    {
        using var f = new Fixture();
        f.Store.Status = "UNAVAILABLE";
        f.Store.Failure = status;
        var result = await RunStoreSequence(f);
        Assert.True(result.HasFailures);
        AssertUnavailable(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Store), false);
        Assert.Equal(1, f.Store.Starts);
        Assert.Contains(status == "CANCELLED" ? "annulée" : "échoué", Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Store).Message);
    }

    [Fact, Trait("Category", "Safety"), Trait("Category", "Windows")]
    public async Task Microsoft_update_unavailable_is_unchanged()
    {
        using var f = new Fixture();
        f.Launcher.MicrosoftUnavailable = true;
        UpdateSequenceStep[] steps = [new("microsoft-update", "Microsoft Update", UpdateComponent.MicrosoftUpdate)];
        var result = await f.Service.ExecuteAsync(steps, f.Authority.Issue(f.Service.CreatePreview(steps), new(ConfirmationLevel.Reinforced, null)), null, default);
        Assert.True(result.HasFailures);
        Assert.Equal("Séquence terminée avec erreurs ; consultez les étapes.", result.Message);
        Assert.Equal(0, result.SuccessfulCount);
        Assert.Single(f.Launcher.Requests);
        var microsoft = Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.MicrosoftUpdate);
        Assert.False(microsoft.Succeeded);
        AssertUnavailable(microsoft, false);
    }

    private static void AssertUnavailable(UpdateSequenceStepResult result, bool expected) =>
        Assert.Equal(expected, result.WasUnavailable);

    private static async Task<UpdateSequenceResult> RunStoreSequence(Fixture f)
    {
        var scanned = await f.Service.ScanAsync([], default);
        var store = Assert.Single(scanned, s => s.Component == UpdateComponent.Store);
        if (f.Store.Failure == null)
        {
            Assert.True(store.IsInformational);
            Assert.Equal(StoreClient.UnavailableReason, store.Title);
        }
        UpdateSequenceStep[] steps = [Assert.Single(scanned, s => s.Id == "WU:" + SoftwareId), store];
        return await f.Service.ExecuteAsync(steps, f.Authority.Issue(f.Service.CreatePreview(steps), new(ConfirmationLevel.Reinforced, null)), null, default);
    }

    [Theory, Trait("Category", "Safety")]
    [InlineData("1.4.0", false)]
    [InlineData("1.5.0", true)]
    public async Task Final_winget_pass_has_no_installation(string version, bool pinned)
    {
        var runner = new Runner(version);
        var backend = new WindowsUpdateSequenceBackend(runner, null!, null!, () => "helper", new WingetAvailabilityService(runner, ["winget.exe"]));
        var result = await backend.ExecuteAsync(new("winget-final", "Passe finale", UpdateComponent.WingetFinal), default);
        Assert.True(result.Succeeded);
        Assert.Equal(pinned, WingetAvailabilityService.GetCapabilities(version).SupportsIncludePinned);
        Assert.Empty(runner.Requests);
        Assert.DoesNotContain(runner.Requests, r => r.Arguments.Contains("--ignore-security-hash"));
    }

    [Fact, Trait("Category", "Safety")]
    public async Task Winget_refreshes_once_and_final_pass_never_upgrades()
    {
        var runner = new Runner("1.8.0");
        var backend = new WindowsUpdateSequenceBackend(runner, null!, null!, () => "helper", new WingetAvailabilityService(runner, ["winget.exe"]));
        var app = new UpdateItem { Id = "Safe.Package", SourceName = "winget", InstalledVersion = "1.0", AvailableVersion = "1.2" };
        await backend.ExecuteAsync(new(app.Id, "Paquet", UpdateComponent.Winget, app), default);
        await backend.ExecuteAsync(new(app.Id, "Paquet", UpdateComponent.Winget, app), default);
        await backend.ExecuteAsync(new("winget-final", "Passe finale", UpdateComponent.WingetFinal), default);
        Assert.Equal(new[] { "source", "list", "upgrade", "list", "list" }, runner.Requests.Where(r => r.Arguments[0] != "--version").Select(r => r.Arguments[0]));
    }

    [Theory, Trait("Category", "Safety"), Trait("Category", "Windows")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_sequence_never_requests_more_than_two_elevations(bool wingetOnly)
    {
        using var fixture = new Fixture();
        UpdateSequenceStep[] selected = wingetOnly
            ? [new UpdateSequenceStep("winget-final", "Passe finale", UpdateComponent.WingetFinal)]
            : (await fixture.Service.ScanAsync([], default)).Where(s => s.Id.StartsWith("WU:", StringComparison.Ordinal)
                || s.Component is UpdateComponent.Defender or UpdateComponent.MicrosoftUpdate or UpdateComponent.WingetFinal).ToArray();
        var plan = fixture.Authority.Issue(fixture.Service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null));
        var result = await fixture.Service.ExecuteAsync(selected, plan, null, default);
        Assert.False(result.HasFailures);
        Assert.Equal(wingetOnly ? Array.Empty<InterventionId>() : new[] { InterventionId.PrepareMicrosoftUpdates, InterventionId.InstallMicrosoftUpdates }, fixture.Launcher.Requests.Select(r => r.ActionId));
        if (!wingetOnly)
        {
            Assert.Equal(42, fixture.Launcher.Requests[1].RestorePointSequenceNumber);
            Assert.Equal(fixture.Launcher.Requests[0].RestoreSessionId, fixture.Launcher.Requests[1].RestoreSessionId);
            Assert.Equal($"software:{SoftwareId},driver:{DriverId},feature:{FeatureId}", fixture.Launcher.Requests[1].UpdateIdentity);
            Assert.DoesNotContain(fixture.Launcher.Requests, request => request.UpdateIdentity.Split(',').Contains("store"));
        }
    }

    [Theory, Trait("Category", "Safety"), Trait("Category", "Windows")]
    [InlineData(DriverId)]
    [InlineData(FeatureId)]
    public async Task Excluding_category_changes_plan_hash_and_removes_helper_token(string excluded)
    {
        using var f = new Fixture();
        var all = (await f.Service.ScanAsync([], default)).Where(s => s.Id.StartsWith("WU:", StringComparison.Ordinal)).ToArray();
        var selected = all.Where(s => s.Id != "WU:" + excluded).ToArray();
        var original = f.Authority.Issue(f.Service.CreatePreview(all), new(ConfirmationLevel.Reinforced, null));
        Assert.True((await f.Service.ExecuteAsync(selected, original, null, default)).WasRefused);
        Assert.Empty(f.Launcher.Requests);
        var plan = f.Authority.Issue(f.Service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null));
        await f.Service.ExecuteAsync(selected, plan, null, default);
        var targets = f.Launcher.Requests.Last().UpdateIdentity.Split(',');
        Assert.Equal(2, targets.Length);
        Assert.DoesNotContain(targets, t => t.EndsWith(excluded, StringComparison.Ordinal));
        Assert.All(selected, s => Assert.Contains(targets, t => t.EndsWith(s.Id[3..], StringComparison.Ordinal)));
    }

    [Fact, Trait("Category", "Safety")]
    public Task Pending_reboot_is_read_after_sequence_even_when_steps_report_none() => VerifyReboot(false);
    [Fact, Trait("Category", "Safety")]
    public Task Pending_reboot_is_read_after_cancellation() => VerifyReboot(true);
    private static async Task VerifyReboot(bool cancel)
    {
        var probe = new Probe();
        var authority = new ConfirmationService(TimeProvider.System);
        using var cancellation = new CancellationTokenSource();
        var service = new UpdateSequenceService(new Backend(cancel ? cancellation.Cancel : null), authority, probe);
        UpdateSequenceStep[] selected = [new("defender", "Signatures Microsoft Defender", UpdateComponent.Defender), new("winget-final", "Passe finale", UpdateComponent.WingetFinal)];
        var plan = authority.Issue(service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null));

        var result = await service.ExecuteAsync(selected, plan, null, cancellation.Token);
        Assert.Equal(2, probe.Calls);
        Assert.Equal(cancel, result.WasCancelled);
        if (cancel) Assert.Contains("Non lancée", Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.WingetFinal).Message);
        Assert.True(result.RebootRequired);
        Assert.Contains(result.Steps, s => s.Message.Contains("oui, signalé par Maintenance des composants", StringComparison.Ordinal));
    }
    [Fact, Trait("Category", "Safety")]
    public async Task Preparation_launch_failure_is_not_reported_as_success_and_still_probes_reboot()
    {
        var authority = new ConfirmationService(TimeProvider.System);
        var probe = new Probe();
        var service = new UpdateSequenceService(new PreparationFailure(), authority, probe);
        UpdateSequenceStep[] selected = [new("defender", "Signatures Microsoft Defender", UpdateComponent.Defender)];
        var plan = authority.Issue(service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null));
        var result = await service.ExecuteAsync(selected, plan, null, default);
        Assert.True(result.HasFailures);
        Assert.Equal(0, result.SuccessfulCount);
        Assert.Contains(result.Steps, s => s.Step.Component == UpdateComponent.Defender && !s.Succeeded);
        Assert.Equal(2, probe.Calls);
    }
    [Fact, Trait("Category", "Safety"), Trait("Category", "Windows")]
    public async Task Defender_failure_does_not_block_windows_update_or_winget()
    {
        using var f = new Fixture();
        f.Launcher.FailDefender = true;
        var result = await RunReviewedSequence(f);
        Assert.False(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Defender).Succeeded);
        Assert.True(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.MicrosoftUpdate).Succeeded);
        Assert.True(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Windows).Succeeded);
        Assert.Equal(new[] { InterventionId.PrepareMicrosoftUpdates, InterventionId.InstallMicrosoftUpdates }, f.Launcher.Requests.Select(r => r.ActionId));
        AssertTargetedOnly(f);
    }

    [Theory, Trait("Category", "Safety"), Trait("Category", "Windows")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Refused_UAC_or_failed_restore_blocks_only_microsoft_steps(bool refused)
    {
        using var f = new Fixture();
        f.Launcher.RefusePrepare = refused;
        f.Launcher.FailRestore = !refused;
        var result = await RunReviewedSequence(f);
        Assert.Single(f.Launcher.Requests);
        Assert.DoesNotContain(f.Launcher.Requests, r => r.ActionId == InterventionId.InstallMicrosoftUpdates);
        Assert.False(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Windows).Succeeded);
        Assert.True(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Winget).Succeeded);
        Assert.True(Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.WingetFinal).Succeeded);
        AssertTargetedOnly(f);
    }

    private static void AssertTargetedOnly(Fixture f)
    {
        Assert.Equal(0, f.FinalInventory.Reads);
        Assert.Empty(f.FinalInventory.Reader.Requests);
        var upgrade = Assert.Single(f.Runner.Requests, r => r.Arguments[0] == "upgrade");
        Assert.DoesNotContain("--all", upgrade.Arguments);
        Assert.Contains("Safe.Package", upgrade.Arguments);
        Assert.Contains("--exact", upgrade.Arguments);
        Assert.Equal(0, f.Shutdown.Reads);
    }

    [Fact, Trait("Category", "Safety"), Trait("Category", "Windows")]
    public async Task Sequence_report_has_separate_step_results_without_raw_helper_markers()
    {
        using var f = new Fixture();
        f.Launcher.FailDefender = true;
        var result = await RunReviewedSequence(f);
        var report = string.Join("\n", result.Steps.Select(s => s.Step.Title + " : " + s.Message));
        Assert.DoesNotContain("VIRGIL|", report);
        var defender = Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Defender);
        var windows = Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Windows);
        Assert.Contains("Defender", defender.Message);
        Assert.DoesNotContain("Windows logiciel", defender.Message);
        Assert.Contains("Windows logiciel", windows.Message);
        Assert.DoesNotContain("Defender", windows.Message);
        Assert.DoesNotContain("42", windows.Message);
        Assert.Contains("point existant du", Assert.Single(result.Steps, s => s.Step.Component == UpdateComponent.Restore).Message);
    }
    private static Task<UpdateSequenceResult> RunReviewedSequence(Fixture f)
    {
        UpdateSequenceStep[] selected = [
            new("defender", "Signatures Microsoft Defender", UpdateComponent.Defender),
            new("microsoft-update", "Microsoft Update", UpdateComponent.MicrosoftUpdate),
            new("Steam", "Steam", UpdateComponent.Launcher) { SteamSession = new(false, null) },
            new("Safe.Package", "Application", UpdateComponent.Winget, new UpdateItem { Id = "Safe.Package", SourceName = "winget", InstalledVersion = "1.0", AvailableVersion = "1.2" }),
            new("WU:" + SoftwareId, "Windows Update", UpdateComponent.Windows),
            new("winget-final", "Passe finale", UpdateComponent.WingetFinal)
        ];
        return f.Service.ExecuteAsync(selected, f.Authority.Issue(f.Service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null)), null, default);
    }

    private sealed class PreparationFailure : IUpdateSequenceBackend
    {
        public Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(IReadOnlyList<UpdateSequenceStep> steps, CancellationToken token) => throw new InvalidOperationException();
        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token) => throw new InvalidOperationException();
    }

    private sealed class Probe : IPendingRebootProbe
    {
        public int Calls { get; private set; }
        public PendingRebootStatus Read() { Calls++; return new(true, Calls == 1 ? [] : ["Maintenance des composants"]); }
    }
    private sealed class Backend(Action? after) : IUpdateSequenceBackend
    {
        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token) { after?.Invoke(); return Task.FromResult(new UpdateSequenceStepResult(step, true, false, "Terminée")); }
    }
    private const string SoftwareId = "11111111-1111-1111-1111-111111111111:1";
    private const string DriverId = "22222222-2222-2222-2222-222222222222:2";
    private const string FeatureId = "33333333-3333-3333-3333-333333333333:3";
    private sealed class Runner(string version) : IProcessRunner
    {
        public bool IsInventoryReader { get; init; }
        public List<ProcessRunRequest> Requests { get; } = [];
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            Requests.Add(request);
            var script = request.Arguments.Last();
            if (script.Contains("Win32_Process", StringComparison.Ordinal)) return Task.FromResult(new ProcessRunResult(0, "\"ok\"", ""));
            if (script.Contains("Get-MpComputerStatus", StringComparison.Ordinal))
                return Task.FromResult(new ProcessRunResult(0, JsonSerializer.Serialize(new DefenderVersions("1", "2", "3", true)), ""));
            if (script.Contains("CreateUpdateSearcher", StringComparison.Ordinal))
                return Task.FromResult(new ProcessRunResult(0, JsonSerializer.Serialize(new UpdateCatalog(true, false,
                    [new(SoftwareId, "Logiciel", false, false, false, false), new(DriverId, "Pilote", true, false, false, false),
                     new(FeatureId, "Version", false, true, false, false)])), ""));
            if (request.Arguments[0] == "list")
            {
                var installed = Requests.Any(r => r.Arguments[0] == "upgrade") ? "1.2" : "1.0";
                return Task.FromResult(new ProcessRunResult(0, $"Name Id           Version\n-------------------------\nApp  Safe.Package {installed}", ""));
            }
            if (IsInventoryReader && request.Arguments[0] == "upgrade")
            {
                var header = $"{"Name",-25}{"Id",-25}{"Version",-15}{"Available",-15}Source";
                var row = $"{"VLC media player",-25}{"VideoLAN.VLC",-25}{"3.0.20",-15}{"3.0.21",-15}winget";
                return Task.FromResult(new ProcessRunResult(0, header + "\n" + new string('-', header.Length) + "\n" + row + "\n\n1 upgrade available.", ""));
            }
            return Task.FromResult(new ProcessRunResult(0, version, ""));
        }
        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) => throw new InvalidOperationException();
    }
    private sealed class StoreClient : IStoreUpdateClient
    {
        public const string UnavailableReason = "Les droits de ce compte ne permettent pas la mise à jour automatique depuis le Microsoft Store.";
        public string? Status { get; set; }
        public string? Failure { get; set; }
        public int Starts { get; private set; }
        public Task<StoreSearch> SearchAsync(CancellationToken token) => Task.FromResult(
            Failure is not null ? new StoreSearch(true, "", [new("store-package", "store-family", "Application Store", "1.0")])
            : Status == "UNAVAILABLE" ? new StoreSearch(false, UnavailableReason, [])
            : new StoreSearch(true, "", []));
        public Task<IReadOnlyDictionary<string, string>> ReadVersionsAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["store-family"] = "1.0" });
        public Task<StoreStart> StartAsync(StorePackage package, CancellationToken token)
        {
            Starts++;
            return Task.FromResult(new StoreStart(false, Failure == "CANCELLED"
                ? "L'installation a été annulée par le système." : "L'installation a échoué."));
        }
    }
    private sealed class Fixture : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "Virgil-L6b-" + Guid.NewGuid().ToString("N"));
        public ConfirmationService Authority { get; } = new(TimeProvider.System);
        public Launcher Launcher { get; } = new();
        public UpdateSequenceService Service { get; }
        public Runner Runner { get; } = new("1.8.0");
        public Shutdown Shutdown { get; } = new();
        public StoreClient Store { get; } = new();
        public FinalInventory FinalInventory { get; } = new();
        public Fixture()
        {
            Directory.CreateDirectory(directory);
            var store = new ElevatedHelperRequestStore(() => directory, new ElevatedProtocolRoot(), new ElevatedProtocolFiles(), () => Guid.NewGuid().ToByteArray(), () => DateTimeOffset.UtcNow);
            Service = new(new WindowsUpdateSequenceBackend(Runner, store, Launcher, () => "helper", new WingetAvailabilityService(Runner, ["winget.exe"]), Store, FinalInventory), Authority, launcherShutdown: new(Shutdown, TimeProvider.System));
        }
        public void Dispose() => Directory.Delete(directory, true);
    }
    private sealed class FinalInventory : IDriverFinalPassBackend
    {
        public int Reads { get; private set; }
        public Runner Reader { get; } = new("1.8.0") { IsInventoryReader = true };
        public Task<DriverFinalPassInventory> ReadFinalApplicationsAsync(CancellationToken token)
        { Reads++; return new DriverFinalPassWindowsReader(Reader, new WingetAvailabilityService(Reader, ["winget.exe"])).ReadAsync(token); }
    }
    private sealed class Launcher : IElevatedProcessLauncher
    {
        public List<ElevatedInterventionRequest> Requests { get; } = [];
        public bool FailSoftware { get; set; }
        public bool MicrosoftUnavailable { get; set; }
        public bool FailDefender { get; set; }
        public bool RefusePrepare { get; set; }
        public bool FailRestore { get; set; }
        public async Task<int> RunElevatedAsync(string helper, string requestPath, CancellationToken token)
        {
            var request = JsonSerializer.Deserialize<ElevatedInterventionRequest>(await File.ReadAllTextAsync(requestPath))!;
            Requests.Add(request);
            var prepare = request.ActionId == InterventionId.PrepareMicrosoftUpdates;
            if (prepare && RefusePrepare) throw new InvalidOperationException("Élévation refusée.");
            var lines = new List<string>();
            if (prepare)
            {
                if (!FailRestore)
                {
                    lines.Add("VIRGIL|restore-point|OK|42");
                    lines.Add("VIRGIL|restore-point|INFO|point existant du 01/11/2026 (Point vérifié) réutilisé");
                }
            }
            if (prepare && MicrosoftUnavailable) lines.Add("VIRGIL|microsoft-update|UNAVAILABLE|Windows Update seul.");
            foreach (var tokenName in request.UpdateIdentity.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (tokenName == "microsoft-update" && MicrosoftUnavailable) continue;
                if (prepare)
                    lines.Add($"VIRGIL|{tokenName}|{(tokenName == "defender" && FailDefender ? "FAILED" : "OK")}|Résultat {(tokenName == "defender" ? "Defender" : tokenName)}.");
                else
                {
                    Assert.True(WindowsUpdateTarget.Valid(tokenName));
                    var id = tokenName[(tokenName.IndexOf(':') + 1)..];
                    var failure = FailSoftware && id == SoftwareId;
                    lines.Add("VIRGIL|update-item|RESULT|" + JsonSerializer.Serialize(new DriverUpdateOutcome(id, "Offre",
                        failure ? "en erreur" : "mis à jour", failure ? "Échec Windows logiciel." : "Windows logiciel installé.")));
                }
            }
            var failed = prepare && (FailRestore || FailDefender);
            var result = new ElevatedInterventionResult { ActionId = request.ActionId, Nonce = request.Nonce, StartedAt = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow, Status = failed ? InterventionStatus.Failed : InterventionStatus.Completed, SummaryOutput = FailRestore ? "Point de restauration non vérifié." : string.Join("\n", lines) };
            await File.WriteAllTextAsync(request.ResultPath, JsonSerializer.Serialize(result));
            return 0;
        }
    }
    private sealed class Shutdown : ILauncherShutdownBackend
    {
        public int Reads { get; private set; }
        public Task<LauncherSnapshot> ReadAsync(string name, CancellationToken token) { Reads++; return Task.FromResult(new LauncherSnapshot(true, [], ["C:/Games"])); }
        public Task CloseAsync(string executable, bool force, CancellationToken token) => throw new InvalidOperationException();
    }

}
