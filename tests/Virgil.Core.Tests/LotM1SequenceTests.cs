using System.Text.Json;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.ElevatedHelper;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotM1SequenceTests
{
    private static readonly UpdateItem Current = App("Vendor.Current");
    private static readonly UpdateItem Busy = App("Vendor.Busy");
    private static readonly UpdateItem PowerShell = App("Microsoft.PowerShell");
    private static readonly UpdateSequenceStep Final = new("winget-final", "Passe finale", UpdateComponent.WingetFinal);
    private static readonly UpdateSequenceStep Software = new("software", "Windows Update", UpdateComponent.Windows);

    [Fact]
    public async Task Only_targeted_apps_run_before_windows_and_final_is_read_only()
    {
        var backend = new Backend { AlreadyCurrent = true };
        backend.Inventories.Enqueue(new(true, [Current, Busy, PowerShell], ""));
        backend.Inventories.Enqueue(new(true, [Busy, PowerShell], ""));
        backend.Inventories.Enqueue(new(true, [Busy with { Id = "vendor.busy" }, PowerShell], ""));
        backend.Inventories.Enqueue(new(true, [], ""));
        var authority = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, authority);

        var result = await Run(service, authority, [Step(Current), Step(Busy), Step(PowerShell), Software, Final]);

        Assert.Equal(new[] { "prepare", "source", Busy.Id, PowerShell.Id, "windows" }, backend.Events);
        Assert.Equal(4, backend.Inventories.Count);
        var current = Assert.Single(result.Steps, r => r.Step.Id == Current.Id);
        Assert.True(current.Succeeded);
        Assert.Equal("à jour", current.VerifiedStatus);
        Assert.Contains("déjà à jour (vérifié", current.Message);
        var busy = Assert.Single(result.Steps, r => r.Step.Id == Busy.Id);
        Assert.False(busy.Succeeded);
        Assert.Contains("en cours d'exécution", busy.Message);
        var powershell = Assert.Single(result.Steps, r => r.Step.Id == PowerShell.Id);
        Assert.False(powershell.Succeeded);
        Assert.Contains("Fermez PowerShell 7, puis réessayez", powershell.Message);
        Assert.Contains(result.Steps, r => r.Step.Id == Final.Id && r.Succeeded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Empty_inventory_does_not_trigger_a_second_bulk_pass(bool complete)
    {
        var backend = new Backend();
        backend.Inventories.Enqueue(new(true, [Current], ""));
        backend.Inventories.Enqueue(new(complete, [], ""));
        backend.Inventories.Enqueue(new(complete, [], ""));
        backend.Inventories.Enqueue(new(true, [], ""));
        var authority = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, authority);

        await Run(service, authority, [Step(Current), Final]);

        Assert.Equal(new[] { "source", Current.Id }, backend.Events);
        Assert.Equal(4, backend.Inventories.Count);
    }

    [Fact]
    public async Task Unchecked_final_pass_limits_execution_to_selected_apps()
    {
        var backend = new Backend();
        var authority = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, authority);
        await Run(service, authority, [Step(Current)]);
        Assert.Equal(new[] { "source", Current.Id }, backend.Events);
    }

    [Theory]
    [InlineData(unchecked((int)0x8A15002B))]
    [InlineData(unchecked((int)0x8A15004F))]
    public async Task Targeted_no_applicable_upgrade_cannot_prove_current(int exitCode)
    {
        var backend = new Backend { ExitCode = exitCode };
        var result = await backend.ExecuteAsync(Step(Current), default);
        Assert.False(result.Succeeded);
        Assert.Equal("en erreur", result.VerifiedStatus);
        Assert.Contains($"0x{exitCode:X8}", result.Message);
        Assert.Contains("1.0 → 1.0", result.Message);
    }

    [Fact]
    public async Task Unsupported_providers_share_one_neutral_row_and_bios_keeps_its_own()
    {
        const string label = "Fournisseurs détectés : Fabricant A, Fabricant B. Versions hors Windows Update à vérifier chez le fabricant.";
        var backend = new Backend();
        var authority = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, authority);
        var steps = await service.ScanAsync([], default);
        var row = Assert.Single(steps, s => s.Id == "drivers-unoffered");
        Assert.True(row.IsInformational);
        Assert.Equal(label, row.Title);
        Assert.Contains(steps, s => s.Id == "BIOS" && s.IsInformational);
        Assert.DoesNotContain(steps, s => s.Id.StartsWith("Provider:", StringComparison.Ordinal));

        var result = await Run(service, authority, steps.Where(s => s.Id == "drivers").ToArray());
        var card = Assert.Single(result.Steps, r => r.Step.Id == row.Id);
        Assert.Equal(label, card.Message);
        Assert.True(card.WasSkipped);
        Assert.Equal("non pris en charge automatiquement", card.VerifiedStatus);
        Assert.Contains("Fabricant A", JsonSerializer.Serialize(card));
        Assert.Contains("Fabricant B", JsonSerializer.Serialize(card));
        Assert.Contains(result.Steps, r => r.Step.Id == "BIOS" && r.Message == UpdateSequenceService.BiosInformationMessage);
    }

    [Fact]
    public async Task Windows_update_in_progress_text_is_excluded_from_the_final_output()
    {
        var progress = new RecordingProgress();
        var result = await UpdateMaintenanceRunner.ExecuteAsync(new()
        {
            ActionId = InterventionId.InstallMicrosoftUpdates, UpdateIdentity = "software:11111111-1111-1111-1111-111111111111:1",
            RestoreSessionId = Commands.Session, RestorePointSequenceNumber = 12
        }, new Commands(), new EmptyWindowsUpdate(), progress: progress);

        Assert.False(result.Success);
        var item = Assert.Single(result.Message.Split('\n'), line => line.StartsWith("VIRGIL|update-item|RESULT|", StringComparison.Ordinal));
        var outcome = JsonSerializer.Deserialize<DriverUpdateOutcome>(item.Split('|', 4)[3]);
        Assert.Equal("à vérifier", outcome!.Status);
        Assert.Equal("11111111-1111-1111-1111-111111111111:1", outcome.Identity);
        Assert.Contains("Rien à installer", result.Message);
        Assert.Contains(progress.Steps, s => s.Contains("ne peut pas être interrompue", StringComparison.Ordinal));
        Assert.DoesNotContain("ne peut pas être interrompu", result.Message);
    }

    private static Task<UpdateSequenceResult> Run(UpdateSequenceService service, ConfirmationService authority, UpdateSequenceStep[] selected) =>
        service.ExecuteAsync(selected, authority.Issue(service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null)), null, default);

    private static UpdateItem App(string id) => new() { Id = id, Name = id, InstalledVersion = "1.0", SourceName = "winget", AvailableVersion = "2.0", Status = UpdateItemStatus.Available };
    private static UpdateSequenceStep Step(UpdateItem app) => new(app.Id, app.Name, UpdateComponent.Winget, app);

    private sealed class Backend : IUpdateSequenceBackend, IProcessRunner, IDriverFinalPassBackend,
        IDriverSequenceBackend, IDriverInventoryReader, IBiosInformationReader, IDriverPackageSource
    {
        private readonly WindowsUpdateSequenceBackend _windows;

        public Backend() => _windows = new(this, null!, null!, () => "helper.exe", new WingetAvailabilityService(this, ["winget.exe"]));

        public bool AlreadyCurrent { get; init; }
        public int ExitCode { get; init; }
        public List<string> Events { get; } = [];
        public Queue<DriverFinalPassInventory> Inventories { get; } = new();
        public IDriverInventoryReader DriverInventory => this;
        public IBiosInformationReader Bios => this;
        public IDriverPackageSource DriverPackages => this;

        public void BeginExecution(string restoreSessionId) => _windows.BeginExecution(restoreSessionId);
        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token) => _windows.ExecuteAsync(step, token);
        public Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(IReadOnlyList<UpdateSequenceStep> steps, CancellationToken token)
        {
            if (steps.Count == 0)
            {
                Events.Add("prepare");
                return Task.FromResult<IReadOnlyList<UpdateSequenceStepResult>>(
                    [new(new("restore", "Restauration", UpdateComponent.Restore), true, false, "Vérifié") { RestorePointVerified = true }]);
            }
            Events.Add("windows");
            return Task.FromResult<IReadOnlyList<UpdateSequenceStepResult>>(steps.Select(s => new UpdateSequenceStepResult(s, true, false, "Terminé")).ToArray());
        }

        public Task<DriverFinalPassInventory> ReadFinalApplicationsAsync(CancellationToken token)
        {
            Events.Add("inventory");
            return Task.FromResult(Inventories.Dequeue());
        }

        Task<DriverInventoryReport> IDriverInventoryReader.ReadAsync(CancellationToken token) =>
            Task.FromResult(new DriverInventoryReport { WasAnalyzed = true, Drivers = [new() { Provider = "Fabricant A" }, new() { Provider = "Fabricant B" }] });
        Task<BiosInformation> IBiosInformationReader.ReadAsync(CancellationToken token) => Task.FromResult(new BiosInformation("OEM", "1.2.3"));
        public Task<IReadOnlyList<DriverPackageOffer>> ScanAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<DriverPackageOffer>>([]);
        public Task<UpdateSequenceStepResult> InstallAsync(UpdateSequenceStep step, CancellationToken token) => throw new InvalidOperationException();

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            Assert.Equal("winget.exe", request.FileName);
            if (request.Arguments.SequenceEqual(new[] { "--version" })) return Task.FromResult(new ProcessRunResult(0, "v1.8.0", ""));
            if (request.Arguments[0] == "list")
            {
                var id = request.Arguments[2];
                var version = id == Current.Id && (AlreadyCurrent || ExitCode == 0 && Events.Contains(id)) ? "2.0" : "1.0";
                return Task.FromResult(new ProcessRunResult(0, $"Name {"Id",-24} Version\n---------------------------------------\nApp  {id,-24} {version}", ""));
            }
            if (request.Arguments.Take(2).SequenceEqual(new[] { "source", "update" })) Events.Add("source");
            else if (request.Arguments.Contains("--all"))
            {
                Assert.Equal(WindowsUpdateSequenceBackend.BuildFinalArguments(WingetAvailabilityService.GetCapabilities("1.8.0")), request.Arguments);
                Events.Add("all");
            }
            else
            {
                Assert.Equal("upgrade", request.Arguments[0]);
                Assert.Equal("--id", request.Arguments[1]);
                var id = request.Arguments[2];
                Events.Add(id);
                return Task.FromResult(new ProcessRunResult(id == Busy.Id || id == PowerShell.Id ? unchecked((int)0x8A150101) : ExitCode, "", ""));
            }
            return Task.FromResult(new ProcessRunResult(0, "", ""));
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) => throw new InvalidOperationException();
    }

    private sealed class Commands : IElevatedCommandRunner
    {
        public const string Session = "f813d575-a123-4788-b34a-d547c15c5663";
        public Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec command)
        {
            Assert.Contains("Get-ComputerRestorePoint", command.Arguments.Last());
            var points = new[] { new { SequenceNumber = 12, Description = "Virgil mises à jour " + Session, CreationTime = DateTimeOffset.UtcNow.AddHours(-1) } };
            return Task.FromResult(new ElevatedCommandResult(0, JsonSerializer.Serialize(points), ""));
        }
    }

    private sealed class RecordingProgress : IProgress<InterventionProgress>
    {
        public List<string> Steps { get; } = [];
        public void Report(InterventionProgress value) => Steps.Add(value.Step);
    }

    private sealed class EmptyWindowsUpdate : IWindowsUpdateAgent
    {
        public bool IsServiceRegistered(string serviceId) => false;
        public void AddService(string serviceId, int flags) => throw new InvalidOperationException();
        public Task<IReadOnlyList<IWindowsUpdateItem>> SearchAsync(string criteria, int serverSelection, string? serviceId) =>
            Task.FromResult<IReadOnlyList<IWindowsUpdateItem>>([]);
        public Task DownloadAsync(IReadOnlyList<IWindowsUpdateItem> updates) => throw new InvalidOperationException();
        public Task<WindowsUpdateInstallResult> InstallAsync(IReadOnlyList<IWindowsUpdateItem> updates) => throw new InvalidOperationException();
    }
}
