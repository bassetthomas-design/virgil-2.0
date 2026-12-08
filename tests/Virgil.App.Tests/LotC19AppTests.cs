using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Virgil.App.Speech;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Actions;
using Virgil.Core.Diagnostic;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC19AppTests
{
    private const string InitialWindowsStatus = "1 mise à jour Windows Update détectée.";
    private const string InitialWingetStatus = "1 mise à jour détectée via WinGet.";
    private const string CurrentWindowsStatus = "À jour selon Windows Update.";
    private const string CurrentWingetStatus = "À jour selon WinGet.";
    private const string Failure = "Mise à jour non terminée : paquet introuvable.";

    [Fact]
    public async Task Counter_never_exceeds_total_and_total_never_shrinks()
    {
        var fixture = CreateSequenceFixture(progress:
            [new(1, 8, "Applications", "Recherche"), new(9, 8, "Applications", "Installation"),
             new(10, 8, "Applications", "Vérification"), new(3, 5, "Applications", "Contrôle")]);
        var texts = new List<string>();
        fixture.Vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(UpdatesViewModel.SequenceStepText)) texts.Add(fixture.Vm.SequenceStepText);
        };

        await RunSequence(fixture);

        Assert.Contains(texts, text => text.StartsWith("Étape 9/9 —", StringComparison.Ordinal));
        Assert.Contains(texts, text => text.StartsWith("Étape 10/10 —", StringComparison.Ordinal));
        Assert.Contains("Étape 10/10 — Contrôle final des sources…", texts);
        var totals = new List<int>();
        foreach (var text in texts)
        {
            var match = Regex.Match(text, @"^Étape (\d+)/(\d+)");
            if (!match.Success) continue;
            var current = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var total = int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.InRange(current, 0, total);
            totals.Add(total);
        }
        Assert.Equal(totals.Order().ToArray(), totals.ToArray());
    }

    [Fact]
    public async Task Report_lists_failed_actions_in_errors()
    {
        var fixture = CreateSequenceFixture(fails: true);
        await RunSequence(fixture);

        var report = Assert.IsType<ReportEntry>(fixture.History.Report);
        var action = Assert.Single(report.ExecutedActions);
        Assert.Equal(ReportActionStatus.Failed, action.Status);
        Assert.Equal("PowerShell 7 : " + Failure, Assert.Single(report.Errors));
    }

    [Fact]
    public async Task Report_without_failure_has_no_errors()
    {
        var fixture = CreateSequenceFixture();
        await RunSequence(fixture);

        var report = Assert.IsType<ReportEntry>(fixture.History.Report);
        Assert.Equal(ReportActionStatus.Executed, Assert.Single(report.ExecutedActions).Status);
        Assert.Empty(report.Errors);
    }

    [Fact]
    public async Task Final_check_refreshes_windows_update_and_winget_cards()
    {
        var fixture = CreateSequenceFixture();
        await RunSequence(fixture, vm =>
        {
            Assert.Equal(InitialWindowsStatus, vm.WindowsUpdateStatus);
            Assert.Equal(InitialWingetStatus, vm.WingetStatus);
        });

        Assert.Equal(CurrentWindowsStatus, fixture.Vm.WindowsUpdateStatus);
        Assert.Equal(CurrentWingetStatus, fixture.Vm.WingetStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Final_check_hides_module_button_only_when_module_is_present(bool stillMissing)
    {
        var scan = new Scan(FinalScan() with { IsWingetClientModuleMissing = stillMissing });
        var fixture = CreateSequenceFixture(scan);

        await RunSequence(fixture, vm => Assert.True(vm.IsModuleInstallVisible));

        Assert.Equal(stillMissing, fixture.Vm.IsModuleInstallVisible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unreliable_final_scan_keeps_previous_cards(bool winGetError)
    {
        var final = FinalScan();
        final = winGetError
            ? final with { Errors = ["Lecture des applications incomplète."] }
            : final with { WindowsUpdate = new() };
        var fixture = CreateSequenceFixture(new Scan(final));

        await RunSequence(fixture);

        Assert.Equal(winGetError ? CurrentWindowsStatus : InitialWindowsStatus, fixture.Vm.WindowsUpdateStatus);
        Assert.Equal(winGetError ? InitialWingetStatus : CurrentWingetStatus, fixture.Vm.WingetStatus);
        Assert.Equal(winGetError, fixture.Vm.IsModuleInstallVisible);
    }

    [Fact]
    public async Task Final_check_does_not_replace_sequence_cards()
    {
        var scan = new Scan(FinalScan());
        var fixture = CreateSequenceFixture(scan);
        object[] entries = [];
        object[] cards = [];
        scan.OnFinal = () =>
        {
            entries = fixture.Vm.Entries.Cast<object>().ToArray();
            cards = fixture.Vm.Operation.Steps.Cast<object>().ToArray();
            Assert.NotEmpty(entries);
            Assert.Single(cards);
        };

        await RunSequence(fixture);

        Assert.Equal(2, scan.Calls);
        Assert.Equal(entries, fixture.Vm.Entries.Cast<object>());
        Assert.Equal(cards, fixture.Vm.Operation.Steps.Cast<object>());
        Assert.Equal(CurrentWingetStatus, fixture.Vm.WingetStatus);
    }

    [Fact]
    public async Task Diagnostic_status_is_shown_once()
    {
        var source = new DiagnosticSource();
        var vm = CreateDiagnostic(source);
        vm.SetPresentation(true, false);
        try
        {
            await vm.PresentationTask;
            Assert.StartsWith("Mesuré à ", vm.Status);
            Assert.Equal("Diagnostic actualisé.", vm.Operation.FinalSummary);

            source.WaitForCancellation = true;
            var refresh = vm.RefreshAsync();
            vm.Operation.CancelCommand.Execute(null);
            await refresh;
            Assert.Contains("Actualisation annulée", vm.Status);
            Assert.Equal(vm.Status, vm.Operation.FinalSummary);
        }
        finally
        {
            vm.SetPresentation(false, false);
        }
    }

    [Fact]
    public void Distributedcom_finding_has_no_action_button_and_own_recommendation()
    {
        var source = new DiagnosticSource();
        var vm = CreateDiagnostic(source);
        var reading = source.Reading;
        var snapshot = DiagnosticSampler.Calculate(reading, reading, 1, DateTimeOffset.UnixEpoch);
        var signals = DiagnosticSignals.Unavailable with
        {
            Errors = DiagnosticValue<WindowsErrorSummary>.Available(new(12, ["Microsoft-Windows-DistributedCOM (12)"]))
        };
        vm.ApplyFindings(DiagnosticAnalyzer.Analyze(snapshot, signals));

        var row = Assert.Single(vm.Findings);
        Assert.Empty(row.Actions);
        Assert.Equal("Aucune action proposée : ces événements sont fréquents et le plus souvent sans gravité.", row.Recommendation);

        signals = signals with { Errors = DiagnosticValue<WindowsErrorSummary>.Available(new(12, ["Kernel-Power (12)"])) };
        vm.ApplyFindings(DiagnosticAnalyzer.Analyze(snapshot, signals));
        Assert.Equal("Mettre à jour…", Assert.Single(Assert.Single(vm.Findings).Actions).Title);
    }

    [Fact]
    public void Neutral_speech_lines_have_no_direction()
    {
        foreach (var key in new[] { "NeutralHumour", "NeutralSober" })
        {
            var lines = VirgilLines.Lists[key];
            Assert.Equal(3, lines.Length);
            Assert.All(lines, line => Assert.DoesNotMatch("ci-dessus|au-dessus|ci-dessous", line));
        }
    }

    [Fact]
    public void Repairs_critical_field_is_collapsed_without_prompt_and_kept_with_it()
    {
        var document = XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
            "src/Virgil.App/Views/InterventionsView.xaml"));
        var field = Assert.Single(document.Descendants(), element => element.Name.LocalName == "TextBox"
            && (string?)element.Attribute("Text") == "{Binding TypedConfirmation, UpdateSourceTrigger=PropertyChanged}");
        Assert.Equal("Confirmation Critique sans point de restauration", (string?)field.Attribute("AutomationProperties.Name"));
        var container = Assert.IsType<XElement>(field.Parent);
        Assert.Equal("StackPanel", container.Name.LocalName);
        var prompt = Assert.Single(container.Elements(), element => element.Name.LocalName == "TextBlock"
            && (string?)element.Attribute("Text") == "{Binding CriticalConfirmationPrompt}");
        Assert.Equal("Wrap", (string?)prompt.Attribute("TextWrapping"));
        Assert.Equal("{StaticResource VirgilHudSecondaryText}", (string?)prompt.Attribute("Style"));
        var trigger = Assert.Single(container.Descendants(), element => element.Name.LocalName == "DataTrigger"
            && (string?)element.Attribute("Binding") == "{Binding CriticalConfirmationPrompt}");
        Assert.Equal("", (string?)trigger.Attribute("Value"));
        var setter = Assert.Single(trigger.Elements(), element => (string?)element.Attribute("Property") == "Visibility");
        Assert.Equal("Collapsed", (string?)setter.Attribute("Value"));
    }

    private static UpdatesSequenceViewModelTests.Fixture CreateSequenceFixture(Scan? scan = null, bool fails = false,
        UpdateSequenceProgress[]? progress = null) =>
        new(wrap: original => new Sequence(original, fails, progress ?? []), scan: scan ?? new Scan(FinalScan()));

    private static async Task RunSequence(UpdatesSequenceViewModelTests.Fixture fixture, Action<UpdatesViewModel>? onPreview = null)
    {
        var previous = SynchronizationContext.Current;
        Task pending;
        SynchronizationContext.SetSynchronizationContext(new InlineContext());
        try
        {
            pending = fixture.Vm.RunAllCommand.ExecuteAsync(null);
            Assert.True(fixture.Vm.IsValidationOpen);
            onPreview?.Invoke(fixture.Vm);
            fixture.Vm.ExecuteDecisionCommand.Execute(null);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        await pending;
    }

    private static UpdateItem PowerShell() => new()
    {
        Id = "Microsoft.PowerShell", Name = "PowerShell 7", Source = UpdateSource.Winget, Status = UpdateItemStatus.Available
    };

    private static UpdateScanReport FinalScan() => new()
    {
        Scope = UpdateScanScope.DeepPreview,
        Winget = new() { IsAvailable = true, ExecutablePath = "winget.exe" },
        WindowsUpdate = new() { Status = CurrentWindowsStatus, AvailabilityState = "à jour" }
    };

    private static DiagnosticViewModel CreateDiagnostic(DiagnosticSource source)
    {
        var authority = new ConfirmationService(TimeProvider.System);
        var module = new DiagnosticModule(new DiagnosticSampler(source, TimeProvider.System), gate: authority);
        return new(module, TimeProvider.System, authority);
    }

    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private sealed class Scan(UpdateScanReport final) : IUpdateScanService
    {
        public int Calls { get; private set; }
        public Action? OnFinal { get; set; }
        public Task<UpdateScanReport> ScanAsync(UpdateScanRequest request, IProgress<string>? progress, CancellationToken token)
        {
            if (++Calls == 1)
            {
                return Task.FromResult(FinalScan() with
                {
                    WindowsUpdate = new() { Status = InitialWindowsStatus, AvailabilityState = "disponible", AvailableCount = 1 },
                    IsWingetClientModuleMissing = true,
                    Items = [PowerShell()]
                });
            }
            OnFinal?.Invoke();
            return Task.FromResult(final);
        }
    }

    private sealed class Sequence(IUpdateSequenceService original, bool fails, UpdateSequenceProgress[] reports) : IUpdateSequenceService
    {
        public Task<IReadOnlyList<UpdateSequenceStep>> ScanAsync(IReadOnlyList<UpdateItem> apps, CancellationToken token)
        {
            var app = Assert.Single(apps);
            return Task.FromResult<IReadOnlyList<UpdateSequenceStep>>([new(app.Id, app.Name, UpdateComponent.Winget, app)]);
        }

        public ActionPreview CreatePreview(IReadOnlyList<UpdateSequenceStep> selected) => original.CreatePreview(selected);

        public Task<UpdateSequenceResult> ExecuteAsync(IReadOnlyList<UpdateSequenceStep> selected, ConfirmedPlan? plan,
            IProgress<UpdateSequenceProgress>? progress, CancellationToken token)
        {
            foreach (var report in reports) progress?.Report(report);
            var step = Assert.Single(selected);
            return Task.FromResult(new UpdateSequenceResult(false, false, false,
                [new(step, !fails, false, fails ? Failure : "Application traitée.")], "Séquence terminée."));
        }
    }

    private sealed class DiagnosticSource : IDiagnosticSource
    {
        public bool WaitForCancellation { get; set; }
        public DiagnosticReading Reading { get; }

        public DiagnosticSource()
        {
            var zero = DiagnosticValue<double>.Available(0);
            var memory = DiagnosticValue<double>.Available(1024);
            var absent = DiagnosticValue<double>.Unavailable("Capteur indisponible.");
            Reading = new(new(new(zero, zero, DiagnosticCounterKind.Gauge), [], zero, zero, absent),
                new(memory, zero, zero, zero, memory, zero), [], [], [], []);
        }

        public async Task<DiagnosticReading> ReadAsync(CancellationToken token)
        {
            if (WaitForCancellation) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Reading;
        }
    }
}
