using Virgil.Contracts;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Actions;
using Virgil.Core.Diagnostic;
using Virgil.Core.Processes;
using Virgil.Core.Startup;
using Virgil.Core.Status;
using Virgil.Infrastructure.Windows.Startup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC20CoreTests
{
    private const string NoUpdate = "Aucune mise à jour d'application détectée au dernier scan approfondi (Windows Update et pilotes non comptés) : aucune action proposée par Virgil.";
    private const string Folder = @"\Microsoft\Windows\Foo\";
    private static readonly DiagnosticSnapshot Healthy = DiagnosticAnalysisTests.Healthy();

    [Fact]
    public void Errors_other_than_distributedcom_keep_the_update_link_when_updates_are_detected()
    {
        var issue = Assert.Single(Analyze(Healthy, Errors(), true).Issues);
        Assert.Equal("windows.errors", issue.Id);
        Assert.Equal(DiagnosticSuggestion.Updates, issue.Suggestion);
        Assert.Null(Read<string>(issue, "Recommendation"));
    }

    [Fact]
    public void Errors_without_detected_updates_have_no_link_and_a_neutral_recommendation()
    {
        var findings = Analyze(Healthy, Errors(), false);
        var issue = Assert.Single(findings.Issues);
        Assert.Equal(DiagnosticSuggestion.None, issue.Suggestion);
        Assert.Equal(Assert.Single(Analyze(Healthy, Errors(), true).Issues).Description, issue.Description);
        Assert.Equal(NoUpdate, Read<string>(issue, "Recommendation"));
        Assert.DoesNotContain(Module().GetActions(findings).OfType<DiagnosticNavigationAction>(),
            action => action.Destination == DiagnosticSuggestion.Updates);
    }

    [Fact]
    public void Distributedcom_only_is_unchanged_whatever_the_update_state()
    {
        var signals = Errors("Microsoft-Windows-DistributedCOM (12)");
        var detected = Assert.Single(Analyze(Healthy, signals, true).Issues);
        var missing = Assert.Single(Analyze(Healthy, signals, false).Issues);
        Assert.Equal(detected, missing);
        Assert.Equal(DiagnosticSuggestion.None, missing.Suggestion);
        Assert.Null(Read<string>(missing, "Recommendation"));
    }

    [Fact]
    public void Failing_device_without_detected_updates_has_no_link()
    {
        var signals = DiagnosticAnalysisTests.Signals() with
        {
            Devices = DiagnosticValue<IReadOnlyList<DeviceProblem>>.Available([new("Carte", 24, 10)])
        };
        var detected = Assert.Single(Analyze(Healthy, signals, true).Issues);
        var missing = Assert.Single(Analyze(Healthy, signals, false).Issues);
        Assert.Equal(DiagnosticSuggestion.Updates, detected.Suggestion);
        Assert.Contains("Consultez Mises à jour avant toute intervention.", detected.Description);
        Assert.Equal(DiagnosticSuggestion.None, missing.Suggestion);
        Assert.Equal("Code problème 10, statut 24.", missing.Description);
        Assert.Equal("Aucune mise à jour d'application détectée au dernier scan approfondi (Windows Update et pilotes non comptés) : vérifiez ce périphérique dans le Gestionnaire de périphériques de Windows.",
            Read<string>(missing, "Recommendation"));
    }

    [Fact]
    public void Other_findings_do_not_depend_on_the_update_state()
    {
        var snapshot = Healthy with
        {
            Cpu = Healthy.Cpu with { TemperatureCelsius = DiagnosticValue<double>.Available(95) },
            Disks = [Healthy.Disks[1] with { FreeBytes = DiagnosticValue<double>.Available(1) }]
        };
        var signals = DiagnosticAnalysisTests.Signals();
        var detected = Analyze(snapshot, signals, true).Issues;
        Assert.Equal(detected.ToArray(), Analyze(snapshot, signals, false).Issues.ToArray());
        Assert.Contains(detected, issue => issue.Id == "cpu.hot");
        Assert.Contains(detected, issue => issue.Id == "space.C:" && issue.Suggestion == DiagnosticSuggestion.Cleanup);
    }

    [Fact]
    public async Task Module_uses_the_update_provider_and_defaults_to_current_behaviour()
    {
        var implicitProvider = Module();
        var disabled = Module(() => false);
        var enabled = Module(() => true);
        Assert.Equal("diagnostic.open.updates", Assert.Single(implicitProvider.GetActions(await implicitProvider.ScanAsync(default))).Id);
        Assert.Empty(disabled.GetActions(await disabled.ScanAsync(default)));
        Assert.Equal("diagnostic.open.updates", Assert.Single(enabled.GetActions(await enabled.ScanAsync(default))).Id);
    }

    [Fact]
    public void Store_records_updates_only_from_a_clean_deep_scan()
    {
        var store = new SystemStatusStore();
        var now = DateTimeOffset.UnixEpoch;
        var changed = 0;
        store.Changed += (_, _) => changed++;
        Assert.Null(Read<MeasuredStatus<int>>(store, "LastDetectedUpdates"));
        Publish(ScanMode.Quick, now, 3, true, []);
        Assert.Null(Read<MeasuredStatus<int>>(store, "LastDetectedUpdates"));
        Publish(ScanMode.Deep, now, 3, true, ["Lecture impossible."]);
        Assert.Null(Read<MeasuredStatus<int>>(store, "LastDetectedUpdates"));
        Publish(ScanMode.Deep, now, 3, true, []);
        Assert.Equal(new MeasuredStatus<int>(3, now), Read<MeasuredStatus<int>>(store, "LastDetectedUpdates"));
        Publish(ScanMode.Deep, now.AddSeconds(-1), 0, true, []);
        Publish(ScanMode.Deep, now.AddSeconds(1), 0, false, []);
        Assert.Equal(new MeasuredStatus<int>(3, now), Read<MeasuredStatus<int>>(store, "LastDetectedUpdates"));
        Publish(ScanMode.Deep, now.AddSeconds(1), 0, true, []);
        Assert.Equal(new MeasuredStatus<int>(0, now.AddSeconds(1)), Read<MeasuredStatus<int>>(store, "LastDetectedUpdates"));

        void Publish(ScanMode mode, DateTimeOffset at, int count, bool analyzed, IReadOnlyList<string> errors)
        {
            var before = changed;
            store.PublishScan(new(at, mode, TimeSpan.Zero, "", null!, null!, new(0, 0, 0, 0, ScanSeverity.Information, ""),
                [], [], null!, new(false, 0, 0, [], []), [], [], [])
            {
                Updates = new() { WasAnalyzed = analyzed, ApplicationUpdates = count, Errors = errors }
            });
            Assert.Equal(before + 1, changed);
        }
    }

    [Fact]
    public async Task Scheduled_task_reader_keeps_the_task_folder()
    {
        var reader = new WindowsScheduledTaskReader(new Runner(new(0, """
            [{"Name":"A","Path":"\\Microsoft\\Windows\\Foo\\","State":"Ready","Command":"a.exe","Trigger":"Logon"},
             {"Name":"B","Path":"\\","State":"Ready","Command":"b.exe"}]
            """, "")));
        var inventory = await reader.ReadAsync(default);
        Assert.Equal(new[] { Folder, @"\" }, inventory.Items.Select(item => Read<string>(item, "TaskFolder")));
    }

    [Fact]
    public async Task Xml_fallback_keeps_the_relative_task_folder()
    {
        var root = Directory.CreateTempSubdirectory("Virgil-C20-");
        try
        {
            var nested = Directory.CreateDirectory(Path.Combine(root.FullName, "Microsoft", "Windows", "Foo"));
            const string xml = "<Task><Triggers><LogonTrigger /></Triggers></Task>";
            await File.WriteAllTextAsync(Path.Combine(nested.FullName, "A"), xml);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "B"), xml);
            var reader = new WindowsScheduledTaskReader(new Runner(new(1, "", "Accès refusé")));
            var inventory = await WindowsStartupInventorySource.ReadScheduledTasksAsync(reader, root.FullName, default);
            Assert.Equal(Folder, Read<string>(Assert.Single(inventory.Items, item => item.Name == "A"), "TaskFolder"));
            Assert.Equal(@"\", Read<string>(Assert.Single(inventory.Items, item => item.Name == "B"), "TaskFolder"));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static DiagnosticSignals Errors(string source = "Kernel-Power (12)") => DiagnosticAnalysisTests.Signals() with
    {
        Errors = DiagnosticValue<WindowsErrorSummary>.Available(new(12, [source]))
    };

    // Les tests compilent aussi sur la base, avant l'ajout des membres publics du lot.
    private static DiagnosticFindings Analyze(DiagnosticSnapshot snapshot, DiagnosticSignals signals, bool detected)
    {
        var method = typeof(DiagnosticAnalyzer).GetMethod(nameof(DiagnosticAnalyzer.Analyze),
            [typeof(DiagnosticSnapshot), typeof(DiagnosticSignals), typeof(DiagnosticSnapshot), typeof(bool)]);
        Assert.NotNull(method);
        return Assert.IsType<DiagnosticFindings>(method.Invoke(null, [snapshot, signals, null, detected]));
    }

    private static T? Read<T>(object target, string name) where T : class
    {
        var property = target.GetType().GetProperty(name);
        Assert.NotNull(property);
        return (T?)property.GetValue(target);
    }

    private static DiagnosticModule Module(Func<bool>? provider = null)
    {
        var sampler = new DiagnosticSampler(new Measurements(), TimeProvider.System);
        var signals = new Signals();
        var gate = new ConfirmationService(TimeProvider.System);
        if (provider is null) return new(sampler, signals, gate: gate);
        return Assert.IsType<DiagnosticModule>(Activator.CreateInstance(typeof(DiagnosticModule), sampler, signals, null, gate, provider));
    }

    private sealed class Signals : IDiagnosticSignalSource
    {
        public Task<DiagnosticSignals> ReadAsync(CancellationToken token) => Task.FromResult(Errors());
    }

    private sealed class Measurements : IDiagnosticSource
    {
        public Task<DiagnosticReading> ReadAsync(CancellationToken token)
        {
            var value = DiagnosticValue<double>.Available(10);
            return Task.FromResult(new DiagnosticReading(new(new(value, value, DiagnosticCounterKind.Gauge),
                [], value, value, value), Healthy.Memory, [], [], [], []));
        }
    }

    private sealed class Runner(ProcessRunResult result) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token) => Task.FromResult(result);

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Lancement inattendu.");
    }
}
