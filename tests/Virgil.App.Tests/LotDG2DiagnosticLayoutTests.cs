using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Diagnostic;
using Xunit;

namespace Virgil.Tests;

public sealed class LotDG2DiagnosticLayoutTests
{
    private const string CriticalTitle = "Processeur : ça chauffe";
    private const string MissingCore = "Indisponible : mesure hors limites";
    private const string SensorHeader = "Capteurs matériels (lecture seule)";
    private const string DiskNote = "Disque : Indisponible : E/S disque par processus non isolables des autres E/S par ces compteurs";
    private static readonly DiagnosticValue<double> Available = DiagnosticValue<double>.Available(25);
    private static readonly DiagnosticValue<double> Missing = DiagnosticValue<double>.Unmeasured(MissingCore);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public void Summary_starts_compact_toggles_and_resets_when_the_screen_closes()
    {
        var vm = CreateViewModel();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        Assert.False(vm.IsSummaryExpanded);
        Assert.True(vm.IsSummaryCollapsed);
        Assert.Equal("Afficher le récapitulatif", vm.SummaryToggleLabel);
        Assert.Empty(vm.PointsToCheck);

        vm.ToggleSummaryCommand.Execute(null);
        Assert.True(vm.IsSummaryExpanded);
        Assert.False(vm.IsSummaryCollapsed);
        Assert.Equal("Masquer le récapitulatif", vm.SummaryToggleLabel);
        Assert.Contains(nameof(vm.IsSummaryExpanded), changed);
        Assert.Contains(nameof(vm.SummaryToggleLabel), changed);

        vm.ToggleSummaryCommand.Execute(null);
        Assert.False(vm.IsSummaryExpanded);
        Assert.Equal("Afficher le récapitulatif", vm.SummaryToggleLabel);
        vm.ToggleSummaryCommand.Execute(null);
        vm.SetPresentation(false, false);
        Assert.False(vm.IsSummaryExpanded);
    }

    [Theory]
    [InlineData(0, "Aucun point à vérifier")]
    [InlineData(1, "1 point à vérifier")]
    [InlineData(5, "5 points à vérifier")]
    public void Compact_summary_counts_all_positive_severities_and_keeps_critical_titles(int count, string label)
    {
        var vm = CreateViewModel();
        vm.ApplyFindings(Findings(count));

        Assert.Equal(label, vm.PointsToCheck);
        Assert.Contains(vm.LastReading, vm.CompactSummary);
        Assert.Contains(vm.Health, vm.CompactSummary);
        Assert.EndsWith(label, vm.CompactSummary);
        Assert.Equal(Math.Min(count, 3), vm.TopFindings.Count);
        if (count > 0) Assert.Equal(CriticalTitle, Assert.Single(vm.CriticalFindingTitles));
        else Assert.Empty(vm.CriticalFindingTitles);
    }

    [Theory]
    [InlineData(OperationFinalState.Succeeded)]
    [InlineData(OperationFinalState.Cancelled)]
    [InlineData(OperationFinalState.Failed)]
    public void Running_operation_is_visible_and_its_bilan_follows_the_summary_and_dismissal(OperationFinalState state)
    {
        var vm = CreateViewModel();
        var updates = new List<bool>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(vm.IsOperationPanelShown)) updates.Add(vm.IsOperationPanelShown);
        };
        Assert.False(vm.IsOperationPanelShown);
        vm.Operation.Start("Actualisation", immediately: true);
        Assert.True(vm.IsOperationPanelShown);
        Assert.Contains(true, updates);
        vm.Operation.Complete("Bilan", finalState: state);
        Assert.True(vm.Operation.IsVisible);
        Assert.False(vm.IsOperationPanelShown);
        Assert.False(updates[^1]);
        vm.ToggleSummaryCommand.Execute(null);
        Assert.True(vm.IsOperationPanelShown);
        Assert.True(updates[^1]);
        vm.Operation.DismissCommand.Execute(null);
        Assert.False(vm.IsOperationPanelShown);
        Assert.False(updates[^1]);
        vm.ToggleSummaryCommand.Execute(null);
        vm.ToggleSummaryCommand.Execute(null);
        Assert.False(vm.IsOperationPanelShown);
    }

    [Fact]
    public async Task Reading_keeps_numbered_unavailable_cores_and_exposes_sensor_lines_separately()
    {
        var vm = CreateViewModel();
        Assert.Empty(vm.SensorDetails);
        vm.SetPresentation(true, false);
        try
        {
            Assert.True(vm.IsOperationPanelShown);
            await vm.PresentationTask.WaitAsync(Limit);
            Assert.False(vm.IsOperationPanelShown);
            Assert.NotNull(vm.Snapshot);
            Assert.Contains("Cœur logique 1 : " + MissingCore, vm.CpuDetails);
            Assert.Contains("Cœur logique 2 : " + MissingCore, vm.CpuDetails);
            Assert.DoesNotContain(SensorHeader, vm.CpuDetails);
            Assert.Equal(new[]
            {
                SensorHeader, "Batterie : Non disponible", "Santé des disques : Non disponible",
                "Température de la zone thermique : 45 °C"
            }, vm.SensorDetails);
        }
        finally { vm.SetPresentation(false, false); }
    }

    [Fact]
    public void Disk_cell_is_short_when_unavailable_and_keeps_the_existing_rate_format()
    {
        var process = new ProcessDiagnostic("test", 42, Available, Available, Available, Missing,
            DiagnosticValue<int>.Available(0), DiagnosticValue<string>.Available(""), DiagnosticValue<string>.Available(""), "");
        Assert.Equal("Indisponible", new DiagnosticProcessRow(process).Disk);
        Assert.Equal("2 Mo/s", new DiagnosticProcessRow(process with
        {
            DiskBytesPerSecond = DiagnosticValue<double>.Available(2 * 1024 * 1024)
        }).Disk);
    }

    [Fact]
    public void Xaml_keeps_the_sensor_block_between_the_only_expander_and_the_seven_tabs()
    {
        var root = TestRepositoryRoot.FindRepositoryRoot();
        var view = XDocument.Load(Path.Combine(root, "src/Virgil.App/Views/DiagnosticView.xaml"));
        XElement Single(string name) => Assert.Single(view.Descendants(), element => element.Name.LocalName == name);
        var toggle = Assert.Single(view.Descendants(), element => (string?)element.Attribute("Command") == "{Binding ToggleSummaryCommand}");
        Assert.Equal("Button", toggle.Name.LocalName);
        Assert.Equal("{Binding SummaryToggleLabel}", (string?)toggle.Attribute("AutomationProperties.Name"));
        var operation = Single("OperationProgressPanel");
        Assert.Equal("{Binding Operation}", (string?)operation.Attribute("DataContext"));
        Assert.Null(operation.Attribute("Visibility"));
        Assert.Equal("{Binding IsOperationPanelShown, Converter={StaticResource DiagnosticBoolToVisibility}}",
            (string?)operation.Parent?.Attribute("Visibility"));

        var expander = Single("Expander");
        Assert.Equal("Tous les constats", (string?)expander.Attribute("Header"));
        var sensors = Assert.Single(view.Descendants(), element => (string?)element.Attribute("ItemsSource") == "{Binding SensorDetails}");
        Assert.Contains(sensors.Descendants(), element => element.Name.LocalName == "WrapPanel");
        Assert.Null(sensors.Attribute("Visibility"));
        var tabs = Single("TabControl");
        Assert.Same(expander.Parent, sensors.Parent);
        Assert.Same(expander.Parent, tabs.Parent);
        Assert.True(XNode.DocumentOrderComparer.Compare(expander, sensors) < 0);
        Assert.True(XNode.DocumentOrderComparer.Compare(sensors, tabs) < 0);
        Assert.Equal(new[]
        {
            "Processeur", "Mémoire", "Disques", "Réseau", "Carte graphique", "Démarrage",
            "Signaux indisponibles — non mesurés ou lectures en échec"
        }, tabs.Elements().Select(tab => (string?)tab.Attribute("Header")));
        var diskNote = Assert.Single(view.Descendants(), element => (string?)element.Attribute("Text") == DiskNote);
        Assert.Same(Single("DataGrid"), diskNote.ElementsAfterSelf().First());
    }

    [Fact, Trait("Category", "Windows")]
    public Task Compact_view_keeps_validation_critical_titles_and_sensors_visible() =>
        ThemeContrastTests.OnStaWithin(Limit, async deadline =>
    {
        var vm = CreateViewModel();
        var view = new DiagnosticView(vm);
        var window = new Window
        {
            Content = view, Width = 900, Height = 560, ShowInTaskbar = false,
            Background = (Brush)Application.Current.FindResource("App.BackgroundBrush")
        };
        window.Show();
        try
        {
            await vm.PresentationTask.WaitAsync(deadline);
            vm.ApplyFindings(Findings(1));
            await WpfConditionWait.LayoutAsync(window, () => VisibleTexts(view), deadline, vm.CompactSummary, CriticalTitle,
                "Aucune action sans votre validation", "Capteurs matériels", "Température de la zone thermique : 45 °C");
            var texts = VisibleTexts(view);
            Assert.DoesNotContain(SensorHeader, texts);
            Assert.DoesNotContain("À vérifier en priorité", texts);
            Assert.DoesNotContain("Mesurer ce qui ralentit le PC et savoir quoi vérifier.", texts);
            var toggle = Assert.Single(Descendants<Button>(view), button => Equals(button.Content, vm.SummaryToggleLabel));
            Assert.True(toggle.IsVisible && toggle.Focusable && toggle.IsTabStop);
            Assert.Equal(vm.SummaryToggleLabel, AutomationProperties.GetName(toggle));
            var tabs = Assert.Single(Descendants<TabControl>(view));
            var details = Assert.Single(Descendants<ScrollViewer>(view),
                scroll => Grid.GetRow(scroll) == 1 && scroll.Content is StackPanel);
            Assert.True(details.ActualHeight > view.ActualHeight / 2);
            Assert.InRange(tabs.TranslatePoint(new Point(0, 0), details).Y, 0, details.ViewportHeight - 1);
        }
        finally { window.Close(); }
    });

    private static DiagnosticViewModel CreateViewModel()
    {
        var clock = new LotFSpeechTests.Clock();
        return new(new DiagnosticModule(new DiagnosticSampler(new Source(), clock)), clock, sensors: new Probe());
    }

    private static DiagnosticFindings Findings(int points)
    {
        var snapshot = new DiagnosticSnapshot(DateTimeOffset.UnixEpoch, new(Available, [], Available, Available, Available),
            new(Available, Available, Available, Available, Available, Available), [], [], [], []);
        var issues = Enumerable.Range(0, points + 1).Select(index => new DiagnosticIssue(index.ToString(),
            index == 0 ? CriticalTitle : "Constat " + index, "", index == points ? 0 : index == 0 ? 3 : 1, 0, "cpu"));
        return new(snapshot, DiagnosticSignals.Unavailable, issues.ToArray(), new(100, false), []);
    }

    private static string[] VisibleTexts(DependencyObject root) => Descendants<TextBlock>(root)
        .Where(block => block.IsVisible && block.ActualHeight > 0 && block.ActualWidth > 0)
        .Select(block => block.Text).ToArray();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private sealed class Source : IDiagnosticSource
    {
        public Task<DiagnosticReading> ReadAsync(CancellationToken cancellationToken)
        {
            var gauge = new DiagnosticCounter(Available, Available, DiagnosticCounterKind.Gauge);
            var core = new DiagnosticCounter(Missing, Missing, DiagnosticCounterKind.Gauge);
            return Task.FromResult(new DiagnosticReading(new(gauge, [core, core], Available, Available, Missing),
                new(Available, Available, Available, Available, Available, Available), [], [], [], []));
        }
    }

    private sealed class Probe : IHardwareSensorProbe
    {
        public Task<HardwareSensorRaw> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new HardwareSensorRaw(null, null, [], new([3182])));
    }
}
