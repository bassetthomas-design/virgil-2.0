using System.IO;
using System.Windows.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Actions;
using Virgil.Core.Diagnostic;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR4Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 16, 24, 0, TimeSpan.Zero);

    private const string NetworkNote = "Débit réseau par programme indisponible. Seuls les connexions TCP établies et les points de terminaison UDP liés sont comptés (IPv4 et IPv6).";

    private static readonly (string Header, string Binding)[] Details =
    [
        ("Processeur", "CpuDetails"),
        ("Mémoire", "MemoryDetails"),
        ("Disques", "DiskDetails"),
        ("Réseau", "NetworkDetails"),
        ("Carte graphique", "GpuDetails"),
        ("Démarrage", "Startup"),
        ("Signaux indisponibles — non mesurés ou lectures en échec", "Unavailable")
    ];

    [Fact]
    public void Diagnostic_details_use_one_tab_bar_and_keep_findings_folded()
    {
        var document = Load();
        var expander = Single(document, "Expander");
        Attributes(expander, ("Header", "Tous les constats"), ("IsExpanded", "False"));
        CheckItems(Assert.Single(expander.Elements()), "Findings",
            ("ItemTemplate", "{StaticResource DiagnosticFindingCard}"));

        var tabs = Single(document, "TabControl");
        Attributes(tabs, ("AutomationProperties.Name", "Détails techniques"), ("Margin", "0,8,0,0"));
        Assert.Equal(Details.Select(detail => detail.Header), tabs.Elements().Select(tab => (string?)tab.Attribute("Header")));
        foreach (var (tab, detail) in tabs.Elements().Zip(Details))
        {
            Assert.Equal("TabItem", tab.Name.LocalName);
            Attributes(tab, ("Header", detail.Header));
            var content = Assert.Single(tab.Elements());
            if (detail.Binding == "NetworkDetails")
            {
                Assert.Equal("StackPanel", content.Name.LocalName);
                Attributes(content, ("Margin", "0,8,0,0"));
                Assert.Collection(content.Elements(), note =>
                {
                    Assert.Equal("TextBlock", note.Name.LocalName);
                    Attributes(note, ("Text", NetworkNote), ("TextWrapping", "Wrap"),
                        ("Style", Resource("VirgilHudSecondaryText")));
                }, items => CheckItems(items, detail.Binding));
            }
            else
            {
                CheckItems(content, detail.Binding, ("Margin", "0,8,0,0"));
            }
        }

        var scroll = Find(document, "ScrollViewer", "Grid.Row", "1");
        var panel = Assert.Single(scroll.Elements());
        Assert.Equal("StackPanel", panel.Name.LocalName);
        var grid = Single(document, "DataGrid");
        var title = Find(panel, "TextBlock", "Text", "Capteurs matériels");
        var sensors = Bound(panel, "ItemsControl", "ItemsSource", "SensorDetails");
        var diskNote = Find(panel, "TextBlock", "Text",
            "Disque : Indisponible : E/S disque par processus non isolables des autres E/S par ces compteurs");
        Assert.Equal(new[] { Find(panel, "TextBlock", "Text", "Détails techniques"), expander, title, sensors, tabs,
            Find(panel, "TextBlock", "Text", "Processus"), diskNote, grid }, panel.Elements());
        Assert.DoesNotContain(grid.Ancestors(), node => node.Name.LocalName is "Expander" or "TabControl" or "TabItem");
    }

    [Fact]
    public void Diagnostic_uses_theme_text_styles_and_result_card()
    {
        var document = Load();
        var stringText = Single(StringTemplate(document), "TextBlock");
        var missingStyles = document.Descendants().Where(node => node.Name.LocalName == "TextBlock"
            && node != stringText && node.Attribute("Style") is null).ToArray();
        Assert.True(missingStyles.Length == 0,
            $"TextBlock sans style : {string.Join(" | ", missingStyles.Select(node => node.Attribute("Text")?.Value))}");
        Assert.Null(stringText.Attribute("Style"));

        (string Text, string Style)[] styles =
        [
            ("Aucune action sans votre validation", "VirgilBodyStrong"),
            ("{Binding LastReading}", "VirgilHudSecondaryText"),
            ("{Binding PartialMeasure}", "VirgilBodyText"),
            ("{Binding PendingLoad}", "VirgilBodyText"),
            ("{Binding Status}", "VirgilHudSecondaryText"),
            (NetworkNote, "VirgilHudSecondaryText"),
            ("{Binding ValidationDetails}", "VirgilBodyText"),
            ("{Binding ValidationSafety}", "VirgilBodyStrong")
        ];
        foreach (var (text, style) in styles)
        {
            var block = Find(document, "TextBlock", "Text", text);
            Assert.True((string?)block.Attribute("Style") == Resource(style), $"Style attendu pour « {text} » : {style}. Attributs observés : {block}.");
        }

        var reading = Bound(document, "TextBlock", "Text", "LastReading");
        var panel = Assert.IsType<XElement>(reading.Parent);
        var card = Assert.IsType<XElement>(panel.Parent);
        Assert.Equal("Border", card.Name.LocalName);
        Attributes(card, ("Style", Resource("VirgilHudCard")), ("Margin", "0,8"), ("Padding", "12"));
        Assert.Same(panel, Assert.Single(card.Elements()));
        Assert.Equal("StackPanel", panel.Name.LocalName);
        Assert.Empty(panel.Attributes());
        Assert.Equal(new[] { reading, Bound(document, "TextBlock", "Text", "Health"),
            Bound(document, "TextBlock", "Text", "PartialMeasure") }, panel.Elements());

        string[] buttonStyles = [Resource("VirgilPrimaryButton"), Resource("VirgilSecondaryButton"), Resource("VirgilSubtleButton")];
        foreach (var element in document.Descendants())
        {
            foreach (var attribute in element.Attributes())
            {
                var message = $"{element.Name.LocalName}, {attribute.Name.LocalName} = {attribute.Value}";
                Assert.False(attribute.Name.LocalName is "FontSize" or "FontWeight" or "FontStyle" or "FontFamily", message);
                if (attribute.Name.LocalName is "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke")
                    Assert.True(attribute.Value.StartsWith('{'), message);
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(attribute.Value,
                    @"#[0-9a-fA-F]{3,8}\b"), message);
            }
            if (element.Name.LocalName == "Button")
                Assert.True(Array.IndexOf(buttonStyles, (string?)element.Attribute("Style")) >= 0,
                    $"Button, Style = {element.Attribute("Style")?.Value}, contenu = {element.Attribute("Content")?.Value}");
        }
    }

    [Fact, Trait("Category", "Windows")]
    public Task Rendered_details_show_one_tab_panel_and_meet_contrast() =>
        ThemeContrastTests.OnStaWithin(TimeSpan.FromSeconds(10), async deadline =>
    {
        var (vm, source) = CreateViewModel();
        var view = new DiagnosticView(vm);
        var window = Show(view);
        try
        {
            Assert.False(vm.IsValidationOpen);
            vm.ToggleSummaryCommand.Execute(null);
            vm.ApplyFindings(Loaded(T0));
            await WpfConditionWait.LayoutAsync(window, () => VisibleTexts(view), deadline,
                "Dernier relevé à 18 h 24", "Détails techniques");
            var tabControl = Assert.Single(Descendants<TabControl>(view));
            var tabs = Descendants<TabItem>(tabControl).ToArray();
            Assert.Equal(Details.Select(detail => detail.Header), tabs.Select(tab => (string)tab.Header));
            Assert.Same(tabs[0], Assert.Single(tabs, tab => tab.IsSelected));
            foreach (var tab in tabs)
            {
                var header = Assert.Single(Descendants<TextBlock>(tab), block => IsVisibleText(block) && Equals(block.Text, tab.Header));
                var brush = tab.IsSelected ? "App.TextPrimaryBrush" : "App.TextSecondaryBrush";
                Assert.Equal(((SolidColorBrush)Application.Current.FindResource(brush)).Color,
                    Assert.IsType<SolidColorBrush>(header.Foreground).Color);
            }

            AssertVisibleDetails(view, "CpuDetails");
            Assert.DoesNotContain(NetworkNote, VisibleTexts(view));
            Assert.DoesNotContain("Windows a quelques réclamations", VisibleTexts(view));
            var expander = Assert.Single(Descendants<Expander>(view));
            Assert.Equal("Tous les constats", expander.Header);
            Assert.False(expander.IsExpanded);
            var grid = Assert.IsType<DataGrid>(view.FindName("ProcessGrid"));
            for (var ancestor = VisualTreeHelper.GetParent(grid); ancestor is not null; ancestor = VisualTreeHelper.GetParent(ancestor))
                Assert.IsNotType<TabItem>(ancestor);

            tabs[3].IsSelected = true;
            await WpfConditionWait.LayoutAsync(window, () => VisibleTexts(view), deadline, NetworkNote);
            Assert.False(tabs[0].IsSelected);
            Assert.Same(tabs[3], Assert.Single(tabs, tab => tab.IsSelected));
            AssertVisibleDetails(view, "NetworkDetails");

            vm.ApplyFindings(Partial(T0));
            Assert.NotEmpty(vm.Unavailable);
            await WpfConditionWait.LayoutAsync(window, () => VisibleTexts(view), deadline, NetworkNote);
            Assert.DoesNotContain(VisibleTexts(view), text => vm.Unavailable.Contains(text));
            tabs[6].IsSelected = true;
            await WpfConditionWait.LayoutAsync(window, () => VisibleTexts(view), deadline, vm.Unavailable.ToArray());
            Assert.Same(tabs[6], Assert.Single(tabs, tab => tab.IsSelected));
            AssertVisibleDetails(view, "Unavailable");
            Assert.Equal(vm.Unavailable.ToArray(), VisibleTexts(view).Where(vm.Unavailable.Contains));

            var measures = Descendants<TextBlock>(view).Where(IsVisibleText).Select(Measure).ToArray();
            Assert.NotEmpty(measures);
            var minimum = measures.MinBy(measure => measure.Ratio);
            output.WriteLine($"Contraste minimal Diagnostic R4 : {minimum.Message} (n={measures.Length})");
            Assert.All(measures, measure => Assert.True(measure.Ratio >= 4.5, measure.Message));
            Assert.False(vm.IsValidationOpen);
            Assert.InRange(source.Reads, 0, 1);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Diagnostic_actions_validation_and_process_grid_are_unchanged()
    {
        var document = Load();
        GuardAttributes(document.Root!,
            (Xaml + "Class", "Virgil.App.Views.DiagnosticView"),
            ("Loaded", "View_Loaded"),
            ("Unloaded", "View_Unloaded"),
            ("IsVisibleChanged", "View_IsVisibleChanged"));
        GuardAttributes(Single(document, "BooleanToVisibilityConverter"),
            (Xaml + "Key", "DiagnosticBoolToVisibility"));
        GuardAttributes(Bound(FindingCard(document), "ItemsControl", "ItemsSource", "Actions"),
            ("ItemsSource", "{Binding Actions}"));
        GuardAttributes(Bound(FindingCard(document), "Button", "Content", "Title"),
            ("Content", "{Binding Title}"),
            ("Command", "{Binding PrepareCommand}"),
            ("HorizontalAlignment", "Left"));
        GuardAttributes(Find(FindingCard(document), "Button", "Content", "Voir les processus"),
            ("Content", "Voir les processus"),
            ("Command", "{Binding ShowProcessesCommand}"),
            ("Visibility", "{Binding ShowsProcesses, Converter={StaticResource DiagnosticBoolToVisibility}}"),
            ("HorizontalAlignment", "Left"));
        GuardAttributes(Bound(document, "ItemsControl", "ItemsSource", "TopFindings"),
            ("ItemsSource", "{Binding TopFindings}"),
            ("ItemTemplate", "{StaticResource DiagnosticFindingCard}"));
        GuardAttributes(Bound(document, "ItemsControl", "ItemsSource", "Findings"),
            ("ItemsSource", "{Binding Findings}"),
            ("ItemTemplate", "{StaticResource DiagnosticFindingCard}"));
        GuardAttributes(Find(document, "Button", "Content", "Actualiser le diagnostic"),
            ("Content", "Actualiser le diagnostic"),
            ("Command", "{Binding RefreshCommand}"),
            ("HorizontalAlignment", "Left"));
        GuardAttributes(Single(document, "OperationProgressPanel"),
            ("DataContext", "{Binding Operation}"),
            ("CancelAutomationId", "DiagnosticCancelButton"));
        GuardAttributes(Bound(document, "TextBlock", "Text", "Status"),
            ("Text", "{Binding Status}"),
            ("AutomationProperties.LiveSetting", "Polite"));
        GuardAttributes(Find(document, "ScrollViewer", "Grid.Row", "1"),
            ("VerticalScrollBarVisibility", "Auto"));
        var grid = Single(document, "DataGrid");
        Assert.DoesNotContain(grid.Ancestors(), node => node.Name.LocalName is "Expander" or "TabControl" or "TabItem");
        GuardAttributes(grid,
            (Xaml + "Name", "ProcessGrid"),
            ("ItemsSource", "{Binding Processes}"),
            ("IsReadOnly", "True"),
            ("AutoGenerateColumns", "False"),
            ("CanUserAddRows", "False"),
            ("Sorting", "Processes_Sorting"),
            ("Height", "400"),
            ("EnableRowVirtualization", "True"),
            ("AutomationProperties.Name", "Processus en lecture seule"));
        var columns = Single(grid, "DataGrid.Columns");
        Assert.Collection(columns.Elements(),
            column => GuardAttributes(column,
                ("Header", "Nom"),
                ("Binding", "{Binding Name}"),
                ("SortMemberPath", "Name")),
            column => GuardAttributes(column,
                ("Header", "PID"),
                ("Binding", "{Binding Pid}"),
                ("CanUserSort", "False")),
            column => GuardAttributes(column,
                ("Header", "CPU"),
                ("Binding", "{Binding Cpu}"),
                ("SortMemberPath", "Cpu")),
            column => GuardAttributes(column,
                ("Header", "Mémoire privée"),
                ("Binding", "{Binding Memory}"),
                ("SortMemberPath", "Memory")),
            column => GuardAttributes(column,
                ("Header", "Ensemble de travail"),
                ("Binding", "{Binding WorkingSet}"),
                ("CanUserSort", "False")),
            column => GuardAttributes(column,
                ("Header", "Disque"),
                ("Binding", "{Binding Disk}"),
                ("SortMemberPath", "Disk")),
            column => GuardAttributes(column,
                ("Header", "Réseau (connexions)"),
                ("Binding", "{Binding Network}"),
                ("SortMemberPath", "Network")),
            column => GuardAttributes(column,
                ("Header", "Éditeur"),
                ("Binding", "{Binding Publisher}"),
                ("CanUserSort", "False")),
            column => GuardAttributes(column,
                ("Header", "Emplacement"),
                ("Binding", "{Binding Path}"),
                ("CanUserSort", "False")),
            column => GuardAttributes(column,
                ("Header", "Explication"),
                ("Binding", "{Binding Explanation}"),
                ("CanUserSort", "False")));
        Assert.All(columns.Elements(), column => Assert.Equal("DataGridTextColumn", column.Name.LocalName));
        var overlay = Find(document, "Grid", "Panel.ZIndex", "20");
        GuardAttributes(overlay,
            ("Grid.RowSpan", "2"),
            ("Panel.ZIndex", "20"),
            ("Background", "{DynamicResource App.OverlayScrimBrush}"),
            ("Visibility", "{Binding IsValidationOpen, Converter={StaticResource DiagnosticBoolToVisibility}}"),
            ("FocusManager.IsFocusScope", "True"),
            ("KeyboardNavigation.TabNavigation", "Cycle"));
        GuardAttributes(Single(overlay, "Border"),
            ("MaxWidth", "760"),
            ("MaxHeight", "680"),
            ("VerticalAlignment", "Center"));
        GuardAttributes(Bound(overlay, "TextBlock", "Text", "ValidationTitle"),
            ("Text", "{Binding ValidationTitle}"),
            ("TextWrapping", "Wrap"));
        GuardAttributes(Single(overlay, "ScrollViewer"),
            ("MaxHeight", "380"),
            ("VerticalScrollBarVisibility", "Auto"));
        GuardAttributes(Find(overlay, "StackPanel", "Orientation", "Horizontal"),
            ("Orientation", "Horizontal"),
            ("HorizontalAlignment", "Right"));
        GuardAttributes(Find(overlay, "Button", "Content", "EXÉCUTER"),
            ("Content", "EXÉCUTER"),
            ("Command", "{Binding ExecuteDecisionCommand}"));
        GuardAttributes(Find(overlay, "Button", "Content", "ANNULER"),
            ("Content", "ANNULER"),
            ("Command", "{Binding CancelConfirmationCommand}"));
    }

    [Fact]
    public void Diagnostic_string_template_and_finding_card_are_unchanged()
    {
        var document = Load();
        Attributes(Assert.Single(StringTemplate(document).Elements()),
            ("Text", "{Binding}"),
            ("TextWrapping", "Wrap"),
            ("Margin", "0,2"));
        Assert.Equal("TextBlock", Assert.Single(StringTemplate(document).Elements()).Name.LocalName);
        Attributes(Single(FindingCard(document), "Border"),
            ("Style", "{StaticResource VirgilHudCard}"),
            ("Margin", "0,4"));
        Attributes(Bound(FindingCard(document), "TextBlock", "Text", "Title"),
            ("Text", "{Binding Title}"),
            ("Style", "{StaticResource VirgilBodyStrong}"),
            ("TextWrapping", "Wrap"));
        Attributes(Bound(FindingCard(document), "TextBlock", "Text", "Description"),
            ("Text", "{Binding Description}"),
            ("Style", "{StaticResource VirgilBodyText}"),
            ("TextWrapping", "Wrap"));
        Attributes(Bound(FindingCard(document), "TextBlock", "Text", "Recommendation"),
            ("Text", "{Binding Recommendation}"),
            ("TextWrapping", "Wrap"),
            ("Style", "{StaticResource VirgilHudSecondaryText}"),
            ("Margin", "0,4"));
        Attributes(Find(document, "TextBlock", "Text", "Diagnostic"),
            ("Text", "Diagnostic"),
            ("Style", "{StaticResource VirgilPageTitle}"));
        Attributes(Find(document, "TextBlock", "Text", "Mesurer ce qui ralentit le PC et savoir quoi vérifier."),
            ("Text", "Mesurer ce qui ralentit le PC et savoir quoi vérifier."),
            ("Style", "{StaticResource VirgilHudSecondaryText}"),
            ("TextWrapping", "Wrap"),
            ("Margin", "0,4,0,0"));
    }

    private static XDocument Load() =>
        XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src/Virgil.App/Views/DiagnosticView.xaml"));

    private static XElement Single(XContainer parent, string name) =>
        Assert.Single(parent.Descendants(), node => node.Name.LocalName == name);

    private static XElement Find(XContainer parent, string name, XName attribute, string value) =>
        Assert.Single(parent.Descendants(), node => node.Name.LocalName == name && (string?)node.Attribute(attribute) == value);

    private static XElement Bound(XContainer parent, string name, XName attribute, string binding) =>
        Find(parent, name, attribute, $"{{Binding {binding}}}");

    private static XElement StringTemplate(XDocument document) =>
        Find(document, "DataTemplate", "DataType", "{x:Type sys:String}");

    private static XElement FindingCard(XDocument document) =>
        Find(document, "DataTemplate", Xaml + "Key", "DiagnosticFindingCard");

    private static string Resource(string name) => $"{{StaticResource {name}}}";

    private static void CheckItems(XElement element, string binding, params (XName Name, string Value)[] extra)
    {
        Assert.Equal("ItemsControl", element.Name.LocalName);
        Attributes(element, [("ItemsSource", $"{{Binding {binding}}}"), .. extra]);
        Assert.Empty(element.Elements());
    }

    private static void Attributes(XElement element, params (XName Name, string Value)[] expected) =>
        CompareAttributes(element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration), expected);

    private static void GuardAttributes(XElement element, params (XName Name, string Value)[] expected) =>
        CompareAttributes(element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration
            && attribute.Name.LocalName is not ("Style" or "Margin" or "Padding" or "Grid.Row" or "Grid.Column")), expected);

    private static void CompareAttributes(IEnumerable<XAttribute> actual, (XName Name, string Value)[] expected) =>
        Assert.Equal(expected.OrderBy(pair => pair.Name.ToString(), StringComparer.Ordinal),
            actual.Select(attribute => (attribute.Name, attribute.Value)).OrderBy(pair => pair.Name.ToString(), StringComparer.Ordinal));

    private static string[] VisibleTexts(DependencyObject view) =>
        Descendants<TextBlock>(view).Where(IsVisibleText).Select(block => block.Text).ToArray();

    private static void AssertVisibleDetails(DiagnosticView view, string expected)
    {
        var bindings = Descendants<ItemsControl>(view).Where(items => items.IsVisible)
            .Select(items => BindingOperations.GetBinding(items, ItemsControl.ItemsSourceProperty)?.Path?.Path)
            .Where(binding => Details.Any(detail => detail.Binding == binding));
        Assert.Equal(expected, Assert.Single(bindings));
    }

    private static DiagnosticValue<T> V<T>(T value) => DiagnosticValue<T>.Available(value);

    private static DiagnosticSnapshot Healthy(DateTimeOffset at) => new(at,
        new(V(10d), [], V(3000d), V(3000d), V(40d)), new(V(16d), V(8d), V(1d), V(1d), V(8d), V(8d)),
        [new("0", "Disque physique", V(0d), V(0d), V(1d), V(1e12), V(1e12), V("Aucune défaillance prédite par Windows (contrôle limité)")),
         new("C:", "Volume", V(0d), V(0d), V(1d), V(100e9), V(50e9), V("Contrôle limité"))], [],
        [new("GPU", V(1d), V(1d), V(1d), V(40d))], []);

    private static DiagnosticSignals Signals() => new(V(new WindowsErrorSummary(0, [])),
        V<IReadOnlyList<DeviceProblem>>([]), V<IReadOnlyList<StartupEntry>>([]), V<IReadOnlyList<ProcessResourceInfo>>([]));

    private static DiagnosticFindings Partial(DateTimeOffset at) =>
        DiagnosticAnalyzer.Analyze(Healthy(at) with { Gpu = [] },
            Signals() with { Errors = DiagnosticSignals.Unavailable.Errors });

    private static DiagnosticFindings Loaded(DateTimeOffset at)
    {
        var h = Healthy(at);
        return DiagnosticAnalyzer.Analyze(h with
        {
            Cpu = h.Cpu with { TemperatureCelsius = V(95d) },
            Disks = [h.Disks[0], h.Disks[1] with { FreeBytes = V(1d) }]
        }, Signals() with
        {
            Errors = V(new WindowsErrorSummary(12, ["Kernel-Power (12)"])),
            Devices = V<IReadOnlyList<DeviceProblem>>([new("Carte", 1024, 28)])
        });
    }

    private static (DiagnosticViewModel ViewModel, NeverSource Source) CreateViewModel()
    {
        var clock = new LotFSpeechTests.Clock();
        var source = new NeverSource();
        var module = new DiagnosticModule(new DiagnosticSampler(source, clock), gate: new ConfirmationService(clock));
        return (new DiagnosticViewModel(module, clock), source);
    }

    private static Window Show(FrameworkElement content)
    {
        var window = new Window { Content = content, Width = 1280, Height = 720,
            Background = (Brush)Application.Current.FindResource("App.BackgroundBrush"),
            Foreground = (Brush)Application.Current.FindResource("App.TextPrimaryBrush"),
            FontFamily = new FontFamily("Segoe UI"), ShowInTaskbar = false };
        window.Show();
        content.Measure(new Size(1280, 720));
        content.Arrange(new Rect(0, 0, 1280, 720));
        window.UpdateLayout();
        return window;
    }

    private static bool IsVisibleText(TextBlock b) => b.IsVisible && b.ActualWidth > 0 && b.ActualHeight > 0 && !string.IsNullOrWhiteSpace(b.Text);

    private static (double Ratio, string Message) Measure(TextBlock block)
    {
        Assert.IsType<SolidColorBrush>(block.Foreground);
        var foreground = ((SolidColorBrush)block.Foreground).Color;
        var background = ((SolidColorBrush)Application.Current.FindResource("App.BackgroundBrush")).Color;
        for (DependencyObject? node = block; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            Brush? brush = node switch { Border b => b.Background, Panel p => p.Background, Control c => c.Background, TextBlock t => t.Background, _ => null };
            if (brush is SolidColorBrush solid && solid.Color.A == 255 && solid.Opacity == 1)
            { background = solid.Color; break; }
        }
        // Composition sRGB du foreground effectif, y compris son canal alpha et l'opacité héritée.
        var opacity = ((Brush)block.Foreground).Opacity * foreground.A / 255d;
        for (DependencyObject? node = block; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement element) opacity *= element.Opacity;
        byte Blend(byte fg, byte bg) => (byte)Math.Round(fg * opacity + bg * (1 - opacity));
        foreground = Color.FromRgb(Blend(foreground.R, background.R), Blend(foreground.G, background.G), Blend(foreground.B, background.B));
        var ratio = ContrastChecker.Ratio(foreground, background);
        return (ratio, $"« {block.Text} » : {foreground} / {background} = {ratio:F2}:1");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private sealed class NeverSource : IDiagnosticSource
    {
        public int Reads { get; private set; }

        public async Task<DiagnosticReading> ReadAsync(CancellationToken token)
        {
            Reads++;
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        }
    }
}
