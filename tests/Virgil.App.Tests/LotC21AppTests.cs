using System.IO;
using System.Text.RegularExpressions;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Actions;
using Virgil.Core.Diagnostic;
using Virgil.Core.Processes;
using Virgil.Core.Reports;
using Virgil.Core.Status;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC21AppTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly UpdateItem Package = new()
    {
        Id = "Exemple.Application", Name = "Application exemple", InstalledVersion = "1.0", AvailableVersion = "2.0"
    };

    [Theory]
    [InlineData("windows.errors", "Windows a signalé des erreurs ces dernières 24 heures.")]
    [InlineData("device.C:", "Un périphérique ne fonctionne pas correctement.")]
    public void Catalog_without_detected_updates_never_links_windows_errors_or_devices_to_updates(string id, string text)
    {
        var item = Catalog(id, updatesDetected: false);
        Assert.Equal(text, item.Text);
        Assert.Equal("Ouvrir Diagnostic", item.Button);
        Assert.Equal("Diagnostic", item.Destination);
        Assert.Equal(Catalog(id, updatesDetected: true).Detail, item.Detail);
    }

    [Theory]
    [InlineData("windows.errors")]
    [InlineData("device.C:")]
    public void Catalog_with_detected_updates_keeps_the_update_link(string id)
    {
        var item = Catalog(id, updatesDetected: true);
        Assert.Equal("Ouvrir Mises à jour", item.Button);
        Assert.Equal("Mises à jour", item.Destination);
        Assert.Equal(item, HomePriorityCatalog.For(Point(id), TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData("updates-preview")]
    [InlineData("updates-sensitive-preview")]
    [InlineData("space.C:")]
    [InlineData("cpu.hot")]
    [InlineData("interventions-recommended")]
    [InlineData("inconnu")]
    public void Catalog_other_entries_do_not_depend_on_the_update_state(string id) =>
        Assert.Equal(Catalog(id, updatesDetected: true), Catalog(id, updatesDetected: false));

    [Fact]
    public async Task Home_priorities_follow_the_detected_updates()
    {
        var store = new SystemStatusStore();
        PublishDiagnostic(store, "windows.errors");
        using var vm = new HomePrioritiesViewModel(store, new Runner(), TimeProvider.System);
        var destinations = new List<string>();
        vm.NavigationRequested += destinations.Add;

        await Open("Ouvrir Diagnostic");
        store.PublishScan(ScanReport(ScanMode.Deep, 2, 1));
        await Open("Ouvrir Mises à jour");
        store.PublishScan(ScanReport(ScanMode.Deep, 0, 2));
        await Open("Ouvrir Diagnostic");
        store.PublishScan(ScanReport(ScanMode.Quick, 5, 3));
        await Open("Ouvrir Diagnostic");

        Assert.Equal(new[] { "Diagnostic", "Mises à jour", "Diagnostic", "Diagnostic" }, destinations);

        async Task Open(string button)
        {
            var item = Assert.Single(vm.Items, item => item.Id == "windows.errors");
            Assert.Equal(button, item.Button);
            await vm.OpenCommand.ExecuteAsync(item);
        }
    }

    [Fact]
    public void Home_priorities_without_any_scan_do_not_link_to_updates()
    {
        var store = new SystemStatusStore();
        using var vm = new HomePrioritiesViewModel(store, new Runner(), TimeProvider.System);
        PublishDiagnostic(store, "device.C:");
        Assert.Null(store.LastDetectedUpdates);
        var item = Assert.Single(vm.Items);
        Assert.Equal("device.C:", item.Id);
        Assert.Equal("Ouvrir Diagnostic", item.Button);
    }

    [Fact]
    public void Home_priorities_source_keeps_its_boundaries()
    {
        var source = File.ReadAllText(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
            "src/Virgil.App/ViewModels/HomePrioritiesViewModel.cs"));
        foreach (var forbidden in new[] { "ScanAsync", "ReadAsync", "ConfirmedPlan", "runas", "IConfirmationService", ".RunAsync(" })
            Assert.DoesNotContain(forbidden, source, StringComparison.OrdinalIgnoreCase);
        Assert.All(Regex.Matches(source, "ms-settings:[a-z-]*"), match => Assert.Equal("ms-settings:backup", match.Value));
        var constructor = Assert.Single(typeof(HomePrioritiesViewModel).GetConstructors());
        Assert.Equal(new[] { typeof(ISystemStatusStore), typeof(IProcessRunner), typeof(TimeProvider) },
            constructor.GetParameters().Select(parameter => parameter.ParameterType));
    }

    [Fact, Trait("Category", "Windows")]
    public Task Failed_single_update_report_lists_its_error() => ThemeContrastTests.OnSta(async () =>
    {
        var (card, report) = await RunSingle(succeeded: false);
        var saved = Assert.IsType<ReportEntry>(report);
        Assert.NotEmpty(card.Detail);
        var action = Assert.Single(saved.ExecutedActions);
        Assert.Equal(ReportActionStatus.Failed, action.Status);
        Assert.Equal(card.Detail, action.Result);
        Assert.Equal(card.Title + " : " + card.Detail, Assert.Single(saved.Errors));
    });

    [Fact, Trait("Category", "Windows")]
    public Task Successful_single_update_report_has_no_errors() => ThemeContrastTests.OnSta(async () =>
    {
        var (_, report) = await RunSingle(succeeded: true);
        var saved = Assert.IsType<ReportEntry>(report);
        Assert.Equal(ReportActionStatus.Executed, Assert.Single(saved.ExecutedActions).Status);
        Assert.Empty(saved.Errors);
    });

    [Theory, Trait("Category", "Windows")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task Refused_or_skipped_single_update_report_has_no_errors(bool refuse, bool skip) =>
        ThemeContrastTests.OnSta(async () =>
        {
            var (_, report) = await RunSingle(succeeded: false, refuse: refuse, skip: skip);
            if (refuse)
            {
                Assert.Null(report);
                return;
            }
            var saved = Assert.IsType<ReportEntry>(report);
            Assert.DoesNotContain(saved.ExecutedActions, action => action.Status == ReportActionStatus.Failed);
            Assert.Empty(saved.Errors);
        });

    private static PriorityPoint Point(string id) => new(id, "Anomalie", "", 0)
        { Source = PrioritySource.Diagnostic, MeasuredAt = Now };

    // Le commit de tests doit aussi compiler avec l'ancienne signature du catalogue.
    private static HomePriorityItem Catalog(string id, bool updatesDetected)
    {
        var method = typeof(HomePriorityCatalog).GetMethod(nameof(HomePriorityCatalog.For),
            [typeof(PriorityPoint), typeof(TimeZoneInfo), typeof(bool)]);
        return method is null ? HomePriorityCatalog.For(Point(id), TimeZoneInfo.Utc)
            : Assert.IsType<HomePriorityItem>(method.Invoke(null, [Point(id), TimeZoneInfo.Utc, updatesDetected]));
    }

    private static void PublishDiagnostic(SystemStatusStore store, string id) =>
        store.PublishDiagnostic(new(
            new DiagnosticSnapshot(Now, new(V(10d), [], V(3000d), V(3000d), V(40d)),
                new(V(16d), V(8d), V(1d), V(1d), V(8d), V(8d)), [], [], [], []),
            new(V(new WindowsErrorSummary(0, [])), V<IReadOnlyList<DeviceProblem>>([]),
                V<IReadOnlyList<StartupEntry>>([]), V<IReadOnlyList<ProcessResourceInfo>>([])),
            [new DiagnosticIssue(id, id, "Anomalie détectée", 2, 10, "Mesure")], new HealthScore(90, false), []));
    private static DiagnosticValue<T> V<T>(T value) => DiagnosticValue<T>.Available(value);
    private static SystemScanReport ScanReport(ScanMode mode, int count, int minutes) =>
        new(Now.AddMinutes(minutes), mode, TimeSpan.Zero, "", null!, null!, new(0, 0, 0, 0, ScanSeverity.Information, ""),
            [], [], null!, new(false, 0, 0, [], []), [], [], [])
        {
            Updates = new() { WasAnalyzed = true, ApplicationUpdates = count }
        };
    private static async Task<(UpdateTextCardViewModel Card, ReportEntry? Report)> RunSingle(bool succeeded, bool refuse = false, bool skip = false)
    {
        var runner = new Runner();
        var history = new History();
        var confirmation = new Confirmation(refuse);
        var backend = new Backend(succeeded, skip);
        var sequence = new UpdateSequenceService(backend, confirmation.Authority, new EmptyPendingRebootProbe());
        var vm = new UpdatesViewModel(new Scan(),
            new WingetUpdateExecutionService(new WingetAvailabilityService(runner), runner, confirmation.Authority),
            new WindowsUpdateStatusService(new EmptyPendingRebootProbe()), runner, history, confirmation, sequence);
        await vm.ScanUpdatesCommand.ExecuteAsync(null);
        history.Report = null;
        var step = new UpdateSequenceStep(Package.Id, Package.Name, UpdateComponent.Winget, Package);
        var pending = vm.RunSingleCommand.ExecuteAsync(step);
        vm.ExecuteDecisionCommand.Execute(null);
        await pending;
        Assert.Equal(refuse ? 0 : 1, backend.Calls);
        return (Assert.Single(vm.SingleCards, card => card.Key == "Winget:" + Package.Id), history.Report);
    }
    private sealed class Runner : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Aucune exécution autorisée.");
        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Aucun lancement autorisé.");
    }
    private sealed class Confirmation(bool refuse) : IConfirmationService
    {
        public ConfirmationService Authority { get; } = new(TimeProvider.System);
        public ConfirmedPlan Issue(ActionPreview preview, ConfirmationConsent consent) =>
            refuse ? throw new ConfirmationRefusedException() : Authority.Issue(preview, consent);
    }
    private sealed class Backend(bool succeeded, bool skip) : IUpdateSequenceBackend
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<string>> DetectLaunchersAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token)
        {
            Assert.Equal(Package.Id, step.Id);
            Calls++;
            return Task.FromResult(new UpdateSequenceStepResult(step, succeeded, false,
                succeeded ? "Installation réussie." : skip ? "Installation ignorée." : "Installation impossible.")
                { WasSkipped = skip });
        }
    }
    private sealed class Scan : IUpdateScanService
    {
        public Task<UpdateScanReport> ScanAsync(UpdateScanRequest request, IProgress<string>? progress, CancellationToken token) =>
            Task.FromResult(new UpdateScanReport { Winget = new() { IsAvailable = true }, Items = [Package] });
    }
    private sealed class History : IReportHistoryService
    {
        public ReportEntry? Report { get; set; }
        public Task<ReportSaveResult> SaveAsync(ReportEntry report, CancellationToken token)
        {
            Report = report;
            return Task.FromResult(new ReportSaveResult { Success = true });
        }
        public Task<ReportHistoryLoadResult> LoadAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<ReportEntry?> GetLatestAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<ReportEntry?> GetAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    }
}
