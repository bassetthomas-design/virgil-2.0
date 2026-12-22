using System.Xml.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR2Tests(ITestOutputHelper output)
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string[] Navigation =
        ["Home", "Scan", "Cleanup", "Diagnostic", "Resources", "Applications", "Updates", "Startup", "Network", "Repair", "Reports", "LocalAi", "LocalAiSettings"];

    private static string AppPath(string path) => Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", path);
    private static XElement Load(string path) => XDocument.Load(AppPath(path)).Root!;
    private static XElement Named(XElement root, string name) => Assert.Single(root.Descendants(), e => (string?)e.Attribute(X + "Name") == name);
    private static XElement Label(XElement root, string text) => Assert.Single(root.Descendants(), e => (string?)e.Attribute("Text") == text);
    private static void Attr(XElement element, string name, string value) => Assert.Equal(value, (string?)element.Attribute(name));
    private static void Style(XElement element, string key) => Attr(element, "Style", "{StaticResource " + key + "}");
    private static XElement Setter(XElement element, string property) => Assert.Single(element.Elements(), e => (string?)e.Attribute("Property") == property);

    [Fact]
    public void Navigation_uses_theme_icons_next_to_uppercase_labels()
    {
        var window = Load("MainWindow.xaml");
        var panel = Named(window, "NavigationPanel");
        var buttons = panel.Elements().ToArray();
        Assert.Equal(Navigation.Select(n => (n == "Repair" ? "Interventions" : n) + "NavButton"),
            buttons.Select(e => (string?)e.Attribute(X + "Name")));
        Assert.DoesNotContain(panel.Descendants(), e => e.Name.LocalName is "Path" or "Rectangle" or "Ellipse");
        foreach (var (button, key) in buttons.Zip(Navigation))
        {
            Assert.Equal("Button", button.Name.LocalName);
            Assert.Null(button.Attribute("Content"));
            Style(button, "VirgilNavButton");
            var blocks = button.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToArray();
            var icon = Assert.Single(blocks, e => (string?)e.Attribute("Style") == "{StaticResource VirgilNavIcon}");
            Attr(icon, "Text", "{StaticResource Icon.Nav." + key + "}");
            var label = Label(button, "{DynamicResource Navigation." + key + "}");
            Assert.Equal("TextBlock", label.Name.LocalName);
            Attr(label, "Grid.Column", "1");
        }
        Attr(buttons[0], "Tag", "Active");
        Style(Label(window, "NAVIGATION"), "VirgilCaption");
    }

    [Fact]
    public void Theme_defines_nav_icons_and_card_host()
    {
        var theme = Load("Themes/TacticalHudTheme.xaml");
        var resources = theme.Elements().ToArray();
        var icons = resources.Where(e => ((string?)e.Attribute(X + "Key"))?.StartsWith("Icon.Nav.", StringComparison.Ordinal) == true).ToArray();
        Assert.Equal(Navigation.Select(n => "Icon.Nav." + n), icons.Select(e => (string?)e.Attribute(X + "Key")));
        Assert.Equal(["\uE80F", "\uE721", "\uEA99", "\uE9D9", "\uE950", "\uE71D", "\uE895", "\uE7E8", "\uE968", "\uE90F", "\uE9F9", "\uE8BD", "\uE713"], icons.Select(e => e.Value));
        Assert.All(icons, e =>
        {
            Assert.Equal(XName.Get("String", "clr-namespace:System;assembly=mscorlib"), e.Name);
            Assert.InRange(Assert.Single(e.Value), '\uE700', '\uF8FF');
        });
        var icon = Assert.Single(resources, e => (string?)e.Attribute(X + "Key") == "VirgilNavIcon");
        Attr(icon, "TargetType", "TextBlock");
        Attr(Setter(icon, "FontFamily"), "Value", "{StaticResource App.IconFontFamily}");
        Attr(Setter(icon, "FontSize"), "Value", "{StaticResource App.FontSize.BodyLarge}");
        Assert.DoesNotContain(icon.Elements(), e => (string?)e.Attribute("Property") == "Foreground");
        var trigger = Assert.Single(icon.Descendants(), e => e.Name.LocalName == "DataTrigger");
        Attr(trigger, "Value", "Active");
        Attr(trigger, "Binding", "{Binding Tag, RelativeSource={RelativeSource AncestorType=Button}}");
        var setter = Assert.Single(trigger.Elements());
        Attr(setter, "Property", "Foreground");
        Attr(setter, "Value", "{DynamicResource App.AccentBrush}");
        var host = Assert.Single(resources, e => (string?)e.Attribute(X + "Key") == "VirgilCardHost");
        Attr(host, "TargetType", "UserControl");
        var border = Assert.Single(Setter(host, "Template").Descendants(), e => e.Name.LocalName == "Border");
        Attr(border, "Background", "{DynamicResource App.CardBrush}");
        Attr(border, "BorderBrush", "{DynamicResource App.BorderBrush}");
        Attr(border, "CornerRadius", "{StaticResource App.CornerRadius.Overlay}");
        Attr(border, "Padding", "{TemplateBinding Padding}");
        var defined = new HashSet<string>(StringComparer.Ordinal);
        const string prefix = "{StaticResource ";
        foreach (var resource in resources)
        {
            foreach (var attribute in resource.DescendantsAndSelf().Attributes().Where(a => a.Value.StartsWith(prefix, StringComparison.Ordinal)))
                Assert.Contains(attribute.Value[prefix.Length..^1], defined);
            if ((string?)resource.Attribute(X + "Key") is { } key)
                defined.Add(key);
        }
    }

    [Fact]
    public void Header_and_release_banner_follow_theme_scale()
    {
        var window = Load("MainWindow.xaml");
        var title = Label(window, "VIRGIL 2.0");
        Style(title, "VirgilSubtitle");
        Assert.DoesNotContain(title.Attributes(), a => a.Name.LocalName is "FontSize" or "FontWeight" or "Foreground");
        Style(Label(window, "AGENT TACTIQUE SYSTÈME"), "VirgilCaption");
        var host = Named(window, "ReleasePanelHost");
        Assert.Equal(X + "Name", Assert.Single(host.Attributes()).Name);
        var border = host.Parent!;
        Assert.Equal("Border", border.Name.LocalName);
        Assert.Null(border.Attribute(X + "Name"));
        Style(border, "VirgilHudCard");
        Assert.Null(border.Attribute("Grid.Row"));
        Assert.Null(border.Attribute("Grid.ColumnSpan"));
        Attr(border, "Margin", "0,0,0,12");
        var release = Load("Views/VirgilReleaseView.xaml");
        var releaseContent = Assert.Single(release.Elements(), e => e.Name.LocalName == "StackPanel");
        Attr(releaseContent, "Margin", "0");
        Assert.DoesNotContain(release.Descendants(), e => e.Name.LocalName == "Button" && e.Attribute("Padding") is not null);
    }

    [Fact]
    public void Home_shows_key_figures_in_cards_and_hosts_panels_in_cards()
    {
        var window = Load("MainWindow.xaml");
        var report = Label(window, "RAPPORT TACTIQUE").Parent!;
        var grid = Assert.Single(report.Elements(), e => e.Name.LocalName == "Grid" && (string?)e.Attribute("Grid.Row") == "2");
        var rows = grid.Elements().Where(e => e.Name.LocalName == "UniformGrid").ToArray();
        var cards = new (string Name, string Label)[] {
            ("GlobalStatusText", "ÉTAT GLOBAL"), ("ReportCpuText", "CPU"), ("ReportRamText", "RAM"),
            ("ReportDiskText", "DISQUE"), ("ReportCleanupText", "NETTOYAGE POTENTIEL"),
            ("ReportRecommendationsText", "RECOMMANDATIONS"), ("ReportErrorsText", "ERREURS")
        };
        Assert.Equal(new[] { "2", "3" }, rows.Select(e => (string?)e.Attribute("Columns")));
        Assert.Equal(new[] { "0", "1" }, rows.Select(e => (string?)e.Attribute("Grid.Row")));
        foreach (var (row, entries) in rows.Zip(new[] { cards[..4], cards[4..] }))
        {
            Assert.Equal(entries.Select(e => e.Name), row.Descendants().Attributes(X + "Name").Select(a => a.Value));
            foreach (var (name, label) in entries)
            {
                var value = Named(row, name);
                var stack = value.Parent!;
                var border = stack.Parent!;
                Assert.Same(row, border.Parent);
                Assert.Equal("Border", border.Name.LocalName);
                Style(border, "VirgilHudCard");
                Assert.Equal("StackPanel", stack.Name.LocalName);
                var caption = Assert.IsType<XElement>(value.PreviousNode);
                Assert.Equal("TextBlock", caption.Name.LocalName);
                Attr(caption, "Text", label);
                Style(caption, "VirgilMicroLabel");
                Style(value, "VirgilBodyStrong");
                Attr(value, "TextWrapping", "Wrap");
                Attr(value, "Margin", "0,4,0,0");
            }
        }
        var scan = Named(window, "MainScanButton");
        Assert.Null(scan.Attribute("FontSize"));
        Attr(scan, "Padding", "24,10");
        Attr(scan, "MinWidth", "220");
        var cleanup = Named(window, "CleanupValueText");
        Style(cleanup, "VirgilSubtitle");
        Assert.Null(cleanup.Attribute("FontSize"));
        var priorities = Load("Controls/HomePrioritiesPanel.xaml");
        var connection = Load("Controls/ConnectionSecurityPanel.xaml");
        Attr(priorities, "Style", "{DynamicResource VirgilCardHost}");
        Attr(connection, "Style", "{DynamicResource VirgilCardHost}");
        Attr(connection, "Padding", "0,0,16,16");
        Attr(Assert.Single(priorities.Elements(), e => e.Name.LocalName == "StackPanel"), "Margin", "16");
        Attr(Assert.Single(priorities.Descendants(), e => e.Name.LocalName == "Button"), "Style", "{DynamicResource VirgilSecondaryButton}");
        Attr(Assert.Single(connection.Elements(), e => e.Name.LocalName == "StackPanel"), "Margin", "18,16,0,0");
        Attr(Named(window, "PrioritiesPanel"), "Margin", "0,12,6,0");
        Attr(Named(window, "ConnectionSecurityPanel"), "Margin", "6,12,0,0");
    }

    [Fact]
    public void Main_window_uses_theme_typography_colors_and_radii_only()
    {
        var window = Load("MainWindow.xaml");
        var errors = window.DescendantsAndSelf().Attributes().Where(a => a.Name.LocalName switch
        {
            "FontSize" or "FontWeight" or "FontStyle" => true,
            "FontFamily" => a.Parent != window || a.Value != "{DynamicResource App.FontFamily}",
            "Background" or "Foreground" or "BorderBrush" or "Fill" or "Stroke" => !a.Value.StartsWith('{') && a.Value != "Transparent",
            "CornerRadius" => !a.Value.StartsWith("{StaticResource App.CornerRadius.", StringComparison.Ordinal),
            _ => false
        }).Select(a => $"{a.Parent!.Name.LocalName} {(string?)a.Parent.Attribute(X + "Name")} {a}").ToArray();
        Assert.True(errors.Length == 0, "Attributs hors thème attendus absents. Attributs observés : " + string.Join(Environment.NewLine, errors));
        Attr(window, "FontFamily", "{DynamicResource App.FontFamily}");
        foreach (var overlay in new[] { "ScanProtocolOverlay", "ReportOverlay" })
            Attr(Named(window, overlay), "Background", "{DynamicResource App.OverlayScrimBrush}");
        Style(Label(window, "SÉLECTION DU PROTOCOLE"), "VirgilSubtitle");
        Style(Label(window, "DERNIER RAPPORT"), "VirgilSubtitle");
        Style(Named(window, "ReportPopupSummaryText"), "VirgilBodyStrong");
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Navigation_states_render_readable_icon_label_and_accent_bar() => ThemeContrastTests.OnSta(async () =>
    {
        const string button = """
            <Button Style="{StaticResource VirgilNavButton}" ATTRIBUTE>
                <Grid>
                    <Grid.ColumnDefinitions><ColumnDefinition Width="28"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                    <TextBlock Style="{StaticResource VirgilNavIcon}" Text="{StaticResource Icon.Nav.Home}"/>
                    <TextBlock Grid.Column="1" Text="{DynamicResource Navigation.Home}"/>
                </Grid>
            </Button>
            """;
        var buttonsXaml = string.Concat(new[] { "Tag=\"Active\"", "", "IsEnabled=\"False\"" }
            .Select(attribute => button.Replace("ATTRIBUTE", attribute, StringComparison.Ordinal)));
        var markup = """
            <Border xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Background="{DynamicResource App.PanelBrush}">
                <StackPanel>
            """ + buttonsXaml + "</StackPanel></Border>";
        Border content;
        try
        {
            content = Assert.IsType<Border>(XamlReader.Parse(markup));
        }
        catch (XamlParseException ex)
        {
            throw new InvalidOperationException(
                "Rendu attendu avec VirgilNavIcon et Icon.Nav.Home. Le chargement XAML a échoué. Ces ressources sont absentes sur la base R1.", ex);
        }
        var buttons = Assert.IsType<StackPanel>(content.Child).Children.Cast<Button>().ToArray();
        var window = new Window { Content = content, Width = 320, Height = 240, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            content.Measure(new Size(320, 240));
            content.Arrange(new Rect(0, 0, 320, 240));
            window.UpdateLayout();
            var states = new[] {
                (Icon: "Accent", Label: "TextPrimary", Background: "Card", Marker: Visibility.Visible),
                (Icon: "TextSecondary", Label: "TextSecondary", Background: "Panel", Marker: Visibility.Collapsed),
                (Icon: "TextDisabled", Label: "TextDisabled", Background: "Panel", Marker: Visibility.Collapsed)
            };
            foreach (var (control, state) in buttons.Zip(states))
            {
                var grid = Assert.IsType<Grid>(control.Content);
                var icon = Assert.IsType<TextBlock>(grid.Children[0]);
                var label = Assert.IsType<TextBlock>(grid.Children[1]);
                var marker = Assert.IsType<Border>(control.Template.FindName("ActiveMarker", control));
                Assert.Equal(state.Marker, marker.Visibility);
                Assert.Equal(BrushColor("Accent"), Assert.IsType<SolidColorBrush>(marker.Background).Color);
                Assert.Equal("Segoe Fluent Icons, Segoe MDL2 Assets", icon.FontFamily.Source);
                Assert.Equal(16d, icon.FontSize);
                Assert.Equal("\uE80F", icon.Text);
                Assert.False(string.IsNullOrWhiteSpace(label.Text));
                var chrome = Assert.IsType<Border>(control.Template.FindName("Chrome", control));
                var background = Assert.IsType<SolidColorBrush>(chrome.Background);
                var effective = background.Color.A == 0 ? Assert.IsType<SolidColorBrush>(content.Background).Color : background.Color;
                Assert.Equal(BrushColor(state.Background), effective);
                foreach (var (block, key) in new[] { (icon, state.Icon), (label, state.Label) })
                {
                    var foreground = Assert.IsType<SolidColorBrush>(block.Foreground).Color;
                    Assert.Equal(BrushColor(key), foreground);
                    var ratio = ContrastChecker.Ratio(foreground, effective);
                    var message = $"{key} sur {state.Background} : {foreground} / {effective} = {ratio:F3}:1";
                    output.WriteLine(message);
                    Assert.True(ratio >= 4.5, message);
                }
            }
        }
        finally { window.Close(); }
    });

    private static Color BrushColor(string name) =>
        Assert.IsType<SolidColorBrush>(Application.Current.Resources["App." + name + "Brush"]).Color;

    [Fact]
    [Trait("Category", "Windows")]
    public Task R2_rendered_pairs_meet_wcag_aa() => ThemeContrastTests.OnSta(() =>
    {
        var pairs = new (string Foreground, string Background)[] {
            ("TextSecondary", "Panel"), ("TextPrimary", "Card"), ("Accent", "Card"),
            ("TextPrimary", "ListHover"), ("TextPrimary", "ListSelected"),
            ("TextDisabled", "Panel"), ("TextDisabled", "Card"),
            ("TextPrimary", "Panel"), ("TextPrimary", "ControlFill"), ("TextSecondary", "ControlFill"),
            ("Success", "ControlFill"), ("Accent", "ControlFill"), ("Alert", "ControlFill"),
            ("TextSecondary", "Card"), ("TextDisabled", "ControlFill"), ("OnAccent", "Accent"),
            ("OnAccent", "AccentLight"), ("OnAccent", "AccentSoft"), ("TextDisabled", "ControlFillPressed"),
            ("TextSecondary", "SecondaryBackground"), ("Success", "Card"), ("Alert", "Card")
        };
        var failures = new List<string>();
        foreach (var (foreground, background) in pairs)
        {
            var fg = BrushColor(foreground);
            var bg = BrushColor(background);
            var ratio = ContrastChecker.Ratio(fg, bg);
            var message = $"{foreground} sur {background} : {fg} / {bg} = {ratio:F3}:1";
            output.WriteLine(message);
            if (ratio < 4.5)
                failures.Add(message);
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        return Task.CompletedTask;
    });

    [Fact]
    public void R2_keeps_names_labels_and_handlers()
    {
        var sources = new (string Path, string[] Labels)[] {
            ("MainWindow.xaml",
            ["--", "-- %", "AGENT TACTIQUE SYSTÈME", "ANALYSE APPROFONDIE", "ANALYSE RAPIDE OU APPROFONDIE",
             "ANNULER", "AUCUN SCAN", "AUCUNE", "COMMUNICATION VIRGIL", "CPU", "DERNIER RAPPORT", "DISQUE",
             "DISQUE SYSTÈME", "EN ATTENTE", "ERREURS", "ERREURS PARTIELLES", "FERMER", "LOCAL", "MÉMOIRE",
             "NAVIGATION", "NETTOYAGE POTENTIEL", "NON ANALYSÉ", "PREVIEW", "RAM", "RAPPORT TACTIQUE",
             "RECOMMANDATIONS", "SCAN COMPLET", "SCAN RAPIDE", "SESSION LOCALE", "SYSTÈME PRÊT", "SÉLECTION DU PROTOCOLE",
             "Sélectionnez le niveau d'analyse. Aucune modification ne sera effectuée.", "VIRGIL", "VIRGIL 2.0",
             "VOIR LE DERNIER RAPPORT", "Virgil 2.0", "ÉTAT GLOBAL", "ÉTAT VIRGIL : REPOS"]),
            ("Controls/HomePrioritiesPanel.xaml", ["PRIORITÉS"]),
            ("Controls/ConnectionSecurityPanel.xaml",
            ["Actualiser", "CONNEXION ET SÉCURITÉ RÉSEAU", "Détails", "Internet", "Protection Wi-Fi", "VPN", "Voir l'écran Réseau"]),
            ("Views/VirgilReleaseView.xaml",
            ["Annuler le téléchargement", "Enregistrer ce réglage", "Mettre à jour", "Ouvrir la page de release", "Vérifier au démarrage (au plus une fois par 24 h)", "Vérifier les mises à jour de Virgil"])
        };
        foreach (var (path, labels) in sources)
        {
            var actual = Load(path).DescendantsAndSelf().Attributes()
                .Where(a => (a.Name.LocalName is "Content" or "Text" or "Header" or "Title") && !a.Value.StartsWith('{'))
                .Select(a => a.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            Assert.Equal(labels.Order(StringComparer.Ordinal), actual);
        }
        var window = Load("MainWindow.xaml");
        Assert.Equal(["Accueil", "Scan", "Nettoyage", "Diagnostic", "Ressources", "Applications", "Mises à jour",
            "Démarrage", "Réseau", "Réparation", "Rapports", "Parler à Virgil", "Réglages IA"],
            Named(window, "NavigationPanel").Elements().Select(e => (string?)e.Attribute("AutomationProperties.Name")));
        (string? Name, string Click)[] expected = [
            ("HomeNavButton", "Home_Click"),
            ("ScanNavButton", "OpenScanProtocol_Click"),
            ("CleanupNavButton", "Cleanup_Click"),
            ("DiagnosticNavButton", "Diagnostic_Click"),
            ("ResourcesNavButton", "Resources_Click"),
            ("ApplicationsNavButton", "Applications_Click"),
            ("UpdatesNavButton", "Updates_Click"),
            ("StartupNavButton", "Startup_Click"),
            ("NetworkNavButton", "Network_Click"),
            ("InterventionsNavButton", "Interventions_Click"),
            ("ReportsNavButton", "Reports_Click"),
            ("LocalAiNavButton", "LocalAi_Click"),
            ("LocalAiSettingsNavButton", "LocalAiSettings_Click"),
            ("MainScanButton", "OpenScanProtocol_Click"),
            ("LastReportButton", "LastReport_Click"),
            ("QuickScanButton", "RunQuickScan_Click"),
            ("DeepScanButton", "RunDeepScan_Click"),
            ("CancelProtocolButton", "CloseScanProtocol_Click"),
            ("CloseReportButton", "CloseReport_Click"),
        ];
        Assert.Equal(expected, window.Descendants().Attributes("Click").Select(a => ((string?)a.Parent!.Attribute(X + "Name"), a.Value)));
    }

    [Fact]
    public void Home_scope_has_no_back_button_and_keeps_virgil_face()
    {
        var paths = Directory.EnumerateFiles(AppPath("Controls"), "*.xaml", SearchOption.AllDirectories)
            .Append(AppPath("MainWindow.xaml")).Append(AppPath("Views/VirgilReleaseView.xaml"));
        foreach (var path in paths)
        {
            var root = XDocument.Load(path).Root!;
            Assert.DoesNotContain(root.DescendantsAndSelf().Attributes(), a => a.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(root.DescendantNodes().OfType<XText>(), t => t.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        }
        var faces = Load("MainWindow.xaml").Descendants().Where(e => e.Name.LocalName == "VirgilCoreControl").ToArray();
        Assert.Equal(new string?[] { "VirgilCore", null, null }, faces.Select(e => (string?)e.Attribute(X + "Name")));
        foreach (var mini in faces.Skip(1))
        {
            Attr(mini, "Width", "72");
            Attr(mini, "Height", "72");
        }
        foreach (var property in new[] { "Width", "Height" })
            Assert.Equal(new[] { "310", "150" }, faces[0].Descendants()
                .Where(e => (string?)e.Attribute("Property") == property).Select(e => (string?)e.Attribute("Value")));
    }
}
