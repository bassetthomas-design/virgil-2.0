using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR1Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static readonly Dictionary<string, string> Palette = new()
    {
        ["App.BackgroundBrush"] = "#202020",
        ["App.SecondaryBackgroundBrush"] = "#1C1C1C",
        ["App.PanelBrush"] = "#272727",
        ["App.CardBrush"] = "#2D2D2D",
        ["App.BorderBrush"] = "#3A3A3A",
        ["App.BorderActiveBrush"] = "#F7A04A",
        ["App.TextPrimaryBrush"] = "#FFFFFF",
        ["App.TextSecondaryBrush"] = "#C5C5C5",
        ["App.TextDisabledBrush"] = "#A6A6A6",
        ["App.AccentBrush"] = "#F7A04A",
        ["App.AccentLightBrush"] = "#FFB86B",
        ["App.AccentSoftBrush"] = "#E8913A",
        ["App.SuccessBrush"] = "#6CCB5F",
        ["App.WarningBrush"] = "#FCE100",
        ["App.AlertBrush"] = "#FF99A4",
        ["App.OnAccentBrush"] = "#1A1A1A",
        ["App.ControlFillBrush"] = "#383838",
        ["App.ControlFillHoverBrush"] = "#424242",
        ["App.ControlFillPressedBrush"] = "#303030",
        ["App.ControlBorderBrush"] = "#474747",
        ["App.ListHoverBrush"] = "#333333",
        ["App.ListSelectedBrush"] = "#383838",
        ["App.ScrollThumbBrush"] = "#8B8B8B",
        ["App.ScrollThumbHoverBrush"] = "#A0A0A0",
        ["App.OverlayScrimBrush"] = "#99000000",
        ["App.SubtleHoverBrush"] = "#14FFFFFF",
        ["AppBackgroundBrush"] = "#202020",
        ["PanelBackgroundBrush"] = "#272727",
        ["CardBackgroundBrush"] = "#2D2D2D",
        ["TextPrimaryBrush"] = "#FFFFFF",
        ["TextSecondaryBrush"] = "#C5C5C5",
    };

    private static readonly string[] Buttons = ["VirgilPrimaryButton", "VirgilSecondaryButton", "VirgilSubtleButton"];
    private static readonly string[] Windows = ["MainWindow.xaml", "AlphaWarningWindow.xaml"];
    private static readonly string[] FontAttributes = ["FontSize", "FontWeight", "FontStyle", "FontFamily"];
    private static readonly string[] ColorAttributes = ["Background", "Foreground", "BorderBrush", "Fill", "Stroke"];

    [Fact]
    public void Theme_defines_r1_palette_scale_and_three_button_levels()
    {
        var theme = Load("Themes/TacticalHudTheme.xaml");
        var keyed = theme.Root!.Elements().Where(e => e.Attribute(Xaml + "Key") is not null)
            .ToDictionary(e => e.Attribute(Xaml + "Key")!.Value);
        Assert.All(Palette.Keys, key => Assert.Equal(Wpf + "SolidColorBrush", keyed[key].Name));

        var values = new Dictionary<string, string>
        {
            ["App.FontFamily"] = "Segoe UI Variable Text, Segoe UI",
            ["App.IconFontFamily"] = "Segoe Fluent Icons, Segoe MDL2 Assets",
            ["App.FontSize.Caption"] = "12", ["App.FontSize.Body"] = "14",
            ["App.FontSize.BodyLarge"] = "16", ["App.FontSize.Subtitle"] = "20",
            ["App.FontSize.Title"] = "28",
            ["App.Space.XS"] = "4", ["App.Space.S"] = "8", ["App.Space.M"] = "12",
            ["App.Space.L"] = "16", ["App.Space.XL"] = "24", ["App.Space.XXL"] = "32",
            ["App.CornerRadius.Control"] = "4", ["App.CornerRadius.Overlay"] = "8",
        };
        Assert.All(values, pair => Assert.Equal(pair.Value, keyed[pair.Key].Value));
        string[] textStyles = ["VirgilPageTitle", "VirgilSubtitle", "VirgilBodyText",
            "VirgilBodyStrong", "VirgilCaption", "VirgilIcon"];
        Assert.All(textStyles.Concat(Buttons), key => Assert.Equal(Wpf + "Style", keyed[key].Name));

        string[] controls = ["ToggleButton", "ListBox", "ListBoxItem", "ListView", "ListViewItem",
            "ComboBox", "ComboBoxItem", "ScrollBar", "TabControl", "TabItem", "TextBox", "ToolTip",
            "DataGrid", "DataGridColumnHeader", "DataGridRow", "DataGridCell", "CheckBox", "RadioButton", "Expander"];
        var styles = theme.Descendants(Wpf + "Style").ToArray();
        var implicitStyles = theme.Root!.Elements(Wpf + "Style").Where(e => e.Attribute(Xaml + "Key") is null).ToArray();
        Assert.All(controls, control => Assert.Single(implicitStyles, e => Targets(e, control)));
        Assert.DoesNotContain(styles, e => Targets(e, "ProgressBar"));
        Assert.All(implicitStyles, style => Assert.DoesNotContain(style.Descendants(Wpf + "Setter"),
            s => (string?)s.Attribute("Property") is "FontSize" or "FontFamily"));
        Assert.Empty(theme.Descendants(Wpf + "DropShadowEffect"));
        Assert.DoesNotContain(theme.Descendants().Attributes(), a =>
            a.Name.LocalName == "Effect" || (a.Name.LocalName == "Property" && a.Value == "Effect"));
        Assert.DoesNotContain(theme.Descendants().Attributes(), a => Regex.IsMatch(a.Value, @"#[0-9a-fA-F]{3,8}\b"));
        Assert.DoesNotContain(theme.Descendants().Where(e => e.Name != Wpf + "Color").SelectMany(e => e.Nodes().OfType<XText>()),
            t => Regex.IsMatch(t.Value, @"#[0-9a-fA-F]{3,8}\b"));
        Assert.All(theme.Descendants(Wpf + "Setter").Where(e => (string?)e.Attribute("Property") == "FontSize"),
            s => Assert.StartsWith("{StaticResource App.FontSize.", (string?)s.Attribute("Value")));

        var labels = keyed.Where(pair => pair.Key.StartsWith("Navigation.", StringComparison.Ordinal)).Select(pair => pair.Value.Value);
        Assert.Equal(new[] { "ACCUEIL", "SCAN", "NETTOYAGE", "DIAGNOSTIC", "RESSOURCES", "APPLICATIONS",
            "MISES À JOUR", "DÉMARRAGE", "RÉSEAU", "RÉPARATION", "RAPPORTS", "PARLER À VIRGIL", "RÉGLAGES IA" }, labels);
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Theme_palette_has_exact_soft_orange_accent_and_distinct_state_colors() => ThemeContrastTests.OnSta(() =>
    {
        Assert.All(Palette, pair => Assert.Equal((Color)ColorConverter.ConvertFromString(pair.Value), Brush(pair.Key).Color));
        var states = new[] { "App.SuccessBrush", "App.WarningBrush", "App.AlertBrush" }.Select(key => Brush(key).Color).ToArray();
        var accents = new[] { "App.AccentBrush", "App.AccentLightBrush", "App.AccentSoftBrush" }.Select(key => Brush(key).Color).ToArray();
        Assert.Equal(states.AsEnumerable(), states.Distinct());
        Assert.All(states, state =>
        {
            Assert.DoesNotContain(state, accents);
            var delta = Math.Abs(Hue(state) - Hue(accents[0]));
            Assert.InRange(Math.Min(delta, 360 - delta), 20, 180);
        });
        return Task.CompletedTask;
    });

    [Fact]
    [Trait("Category", "Windows")]
    public Task Theme_text_pairs_meet_wcag_aa_on_r1_surfaces() => ThemeContrastTests.OnSta(() =>
    {
        string[] texts = ["App.TextPrimaryBrush", "App.TextSecondaryBrush", "App.AccentBrush", "App.AccentLightBrush",
            "App.AccentSoftBrush", "App.SuccessBrush", "App.WarningBrush", "App.AlertBrush", "TextPrimaryBrush", "TextSecondaryBrush"];
        string[] surfaces = ["App.BackgroundBrush", "App.SecondaryBackgroundBrush", "App.PanelBrush", "App.CardBrush",
            "App.ControlFillBrush", "App.ListHoverBrush", "App.ListSelectedBrush"];
        var pairs = (from text in texts from surface in surfaces select (text, surface))
            .Concat([("App.TextPrimaryBrush", "App.ControlFillHoverBrush"), ("App.TextPrimaryBrush", "App.ControlFillPressedBrush"),
                ("App.OnAccentBrush", "App.AccentBrush"), ("App.OnAccentBrush", "App.AccentLightBrush"), ("App.OnAccentBrush", "App.AccentSoftBrush")]);
        var failures = new List<string>();
        foreach (var (text, surface) in pairs)
        {
            var foreground = Brush(text).Color;
            var background = Brush(surface).Color;
            var ratio = ContrastChecker.Ratio(foreground, background);
            var message = $"{text} {foreground} / {surface} {background} = {ratio:F2}:1";
            output.WriteLine(message);
            if (ratio < 4.5)
                failures.Add(message);
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        return Task.CompletedTask;
    });

    [Fact]
    [Trait("Category", "Windows")]
    public Task Three_button_levels_render_with_distinct_backgrounds_and_readable_text() => ThemeContrastTests.OnSta(() =>
    {
        var stack = new StackPanel();
        var card = new Border { Background = Brush("App.CardBrush"), Child = stack };
        foreach (var key in Buttons)
            stack.Children.Add(new Button { Style = Assert.IsType<Style>(Application.Current.Resources[key]), Content = key });
        card.Measure(new Size(400, 200));
        card.Arrange(new Rect(0, 0, 400, 200));

        var backgrounds = new List<Color>();
        foreach (Button button in stack.Children)
        {
            var fill = Assert.IsType<SolidColorBrush>(button.Background).Color;
            var text = Assert.IsType<SolidColorBrush>(button.Foreground).Color;
            var surface = fill.A == 0 ? Brush("App.CardBrush").Color : fill;
            Assert.True(ContrastChecker.Ratio(text, surface) >= 4.5, $"{button.Content} : {text} / {surface}");
            Assert.Null(button.Effect);
            backgrounds.Add(fill);
        }
        Assert.Equal(backgrounds.AsEnumerable(), backgrounds.Distinct());
        return Task.CompletedTask;
    });

    [Fact]
    public void Dark_title_bar_tries_attribute_20_then_19_and_never_throws()
    {
        var type = DarkTitleBarType();
        Assert.True(type.IsAbstract && type.IsSealed);
        var method = type.GetMethod("TryApply", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        var handle = new IntPtr(42);
        const int failure = unchecked((int)0x80070057);
        var calls = new List<int>();
        void Verify(bool expected, IntPtr hwnd, Func<int, int> result, int[] expectedCalls)
        {
            calls.Clear();
            Func<IntPtr, int, int> apply = (observed, attribute) =>
            {
                Assert.Equal(hwnd, observed);
                calls.Add(attribute);
                return result(attribute);
            };
            Assert.Equal(expected, Assert.IsType<bool>(Invoke(method, [hwnd, apply])));
            Assert.Equal(expectedCalls, calls);
        }

        Verify(true, handle, _ => 0, [20]);
        Verify(true, handle, attribute => attribute == 20 ? failure : 0, [20, 19]);
        Verify(false, handle, _ => failure, [20, 19]);
        foreach (var exception in new Exception[] { new DllNotFoundException(), new EntryPointNotFoundException(),
            new BadImageFormatException(), new COMException() })
            Verify(false, handle, _ => throw exception, [20]);
        Verify(false, IntPtr.Zero, _ => 0, []);
    }

    [Fact]
    public void Both_windows_apply_dark_title_bar_on_source_initialized()
    {
        const string handler = "SourceInitialized += (_, _) => Virgil.App.Themes.DarkTitleBar.Apply(this);";
        foreach (var window in Windows)
        {
            var code = Read(window + ".cs");
            var match = Assert.Single(Regex.Matches(code, Regex.Escape(handler)).Cast<Match>());
            var initialize = code.IndexOf("InitializeComponent();", StringComparison.Ordinal);
            Assert.True(initialize >= 0 && match.Index > initialize);
        }
        var source = Read("Themes/DarkTitleBar.cs");
        Assert.Contains("DllImport(\"dwmapi.dll\")", source);
        Assert.Contains("DwmSetWindowAttribute", source);
        Assert.DoesNotContain("OSVersion", source);
        Assert.DoesNotContain("Environment", source);
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Dark_title_bar_apply_is_safe_before_and_after_handle_creation() => ThemeContrastTests.OnSta(() =>
    {
        var method = DarkTitleBarType().GetMethod("Apply", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        var window = new Window { ShowInTaskbar = false, Left = -20000 };
        try
        {
            Invoke(method, [window]);
            window.Show();
            Invoke(method, [window]);
        }
        finally
        {
            window.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void Windows_use_theme_font_family() =>
        Assert.All(Windows, window => Assert.Equal("{DynamicResource App.FontFamily}", (string?)Load(window).Root!.Attribute("FontFamily")));

    [Theory]
    [InlineData("DiagnosticView.xaml")]
    [InlineData("StartupView.xaml")]
    public void Diagnostic_and_startup_views_use_theme_resources_only(string file)
    {
        var view = Load("Views/" + file);
        Assert.DoesNotContain(view.Descendants().Attributes(), a => FontAttributes.Contains(a.Name.LocalName));
        AssertThemeColors(view);
        AssertButtons(view, Buttons);
        if (file == "DiagnosticView.xaml")
        {
            Assert.Single(view.Descendants(Wpf + "Grid"), e => (string?)e.Attribute("Background") == "{DynamicResource App.OverlayScrimBrush}");
            Assert.Equal(new[] { "Tous les constats" }, view.Descendants(Wpf + "Expander").Select(e => (string?)e.Attribute("Header")));
            Assert.Equal(new[] { "Processeur", "Mémoire", "Disques", "Réseau", "Carte graphique", "Démarrage", "Signaux indisponibles — non mesurés ou lectures en échec" }, Assert.Single(view.Descendants(Wpf + "TabControl")).Elements(Wpf + "TabItem").Select(e => (string?)e.Attribute("Header")));
        }
        else
        {
            var confirmation = Assert.Single(view.Descendants(Wpf + "Border"),
                e => ((string?)e.Attribute("Visibility"))?.StartsWith("{Binding IsConfirmationOpen,", StringComparison.Ordinal) == true);
            Assert.Equal("{StaticResource VirgilOverlayCard}", (string?)confirmation.Attribute("Style"));
        }
    }

    [Fact]
    public void Network_view_already_follows_theme_and_stays_untouched()
    {
        var view = Load("Views/NetworkView.xaml");
        AssertThemeColors(view);
        AssertButtons(view, ["VirgilSecondaryButton"]);
    }

    [Fact]
    public void R1_keeps_ui_names_and_uppercase_labels()
    {
        AssertNames("MainWindow.xaml",
        [
            "ActionButtonsPanel", "ApplicationsNavButton", "CancelProtocolButton",
            "ChatMessagesPanel", "ChatScrollViewer", "CleanupDetailText",
            "CleanupMetricCard", "CleanupMetricTransform", "CleanupNavButton",
            "CleanupValueText", "CloseReportButton", "CommunicationContainer",
            "CommunicationStartupTransform", "ConnectionBadgesHost", "ConnectionSecurityPanel",
            "DeepScanButton", "DiagnosticNavButton", "DiskDetailText",
            "DiskMetricCard", "DiskMetricTransform", "DiskValueText",
            "GlobalStatusText", "HeaderPanel", "HomeContentGrid",
            "HomeNavButton", "InternetStatusBadge", "InternetStatusButton",
            "InterventionsNavButton", "LastReportButton",
            "LocalAiNavButton", "LocalAiSettingsNavButton", "MainLayoutGrid",
            "MainScanButton", "MemoryDetailText", "MemoryMetricCard",
            "MemoryMetricTransform", "MemoryValueText", "MetricsContainer",
            "MetricsStartupTransform", "ModuleHostGrid", "NavigationContainer",
            "NavigationPanel", "NavigationStartupTransform", "NetworkNavButton",
            "PopupActionsPanel", "PrioritiesPanel", "PriorityMetricCard",
            "PriorityMetricTransform", "PriorityTile", "QuickScanButton",
            "ReleasePanelHost", "ReportCleanupText", "ReportCpuText",
            "ReportDiskText", "ReportErrorsText", "ReportOverlay",
            "ReportPopupDetailsText", "ReportPopupErrorsText", "ReportPopupRecommendationsText",
            "ReportPopupSummaryText", "ReportRamText", "ReportRecommendationsText",
            "ReportsNavButton", "ResourcesNavButton", "ScanNavButton",
            "ScanProgressPanel", "ScanProtocolOverlay", "SessionTimeText",
            "StartupNavButton", "StatusText", "UpdatesNavButton",
            "VirgilCore", "VirgilMainContainer", "VirgilMainStartupTransform",
            "VirgilStateText", "VpnStatusBadge", "VpnStatusButton",
        ]);
        AssertNames("Views/DiagnosticView.xaml",
        [
            "ProcessGrid",
        ]);
        AssertLabels("Views/DiagnosticView.xaml",
        [
            "ANNULER", "Actualiser le diagnostic", "Aucune action sans votre validation",
            "CPU", "Capteurs matériels", "Carte graphique", "Diagnostic",
            "Disque", "Disque : Indisponible : E/S disque par processus non isolables des autres E/S par ces compteurs",
            "Disques", "Débit réseau par programme indisponible. Seuls les connexions TCP établies et les points de terminaison UDP liés sont comptés (IPv4 et IPv6).",
            "Démarrage", "Détails techniques", "EXÉCUTER",
            "Emplacement", "Ensemble de travail", "Explication",
            "Mesurer ce qui ralentit le PC et savoir quoi vérifier.", "Mémoire", "Mémoire privée",
            "Nom", "PID", "Processeur",
            "Processus", "Réseau", "Réseau (connexions)",
            "Signaux indisponibles — non mesurés ou lectures en échec", "Tous les constats", "Voir les processus",
            "Éditeur",
        ]);
        AssertLabels("Views/StartupView.xaml",
        [
            "Activer", "Actualiser", "Annuler",
            "Confirmer", "Confirmer la modification du démarrage",
            "Démarrage", "Désactiver",
            "Impact estimé", "J’ai compris les effets et je confirme cette modification.", "Nom", "Recommandation", "Restaurer la dernière modification",
            "Sélectionnez une entrée pour modifier son autorisation. Les tâches planifiées restent en lecture seule. Toute modification nécessite votre confirmation, une sauvegarde vérifiée et un point de restauration.",
            "État",
        ]);
        AssertLabels("AlphaWarningWindow.xaml",
        [
            "OK", "Virgil 2.0 — Avertissement bêta",
        ]);
        Assert.Single(Load("Views/UpdatesView.xaml").Descendants(Wpf + "Button"),
            e => (string?)e.Attribute(Xaml + "Name") == "RunSelectedButton" &&
                 (string?)e.Attribute("Content") == "TOUT METTRE À JOUR");
    }

    [Fact]
    public void Virgil_face_files_are_not_part_of_r1()
    {
        var animation = Read("Animation/VirgilCoreAnimationModels.cs");
        string[] eyes = ["#3fe0c5", "#4aa8ff", "#ffc23d", "#ff4d4d", "#5ee07a"];
        Assert.All(eyes, color => Assert.Contains(color, animation));
        Assert.Contains("#ff8c1a", Read("Controls/OperationProgressPanel.xaml"));
    }

    private static bool Targets(XElement style, string control) =>
        (string?)style.Attribute("TargetType") is { } target && (target == control || target == $"{{x:Type {control}}}");

    private static void AssertThemeColors(XDocument view) =>
        Assert.All(view.Descendants().Attributes().Where(a => ColorAttributes.Contains(a.Name.LocalName)),
            a => Assert.StartsWith("{", a.Value));

    private static void AssertButtons(XDocument view, string[] styles)
    {
        var buttons = view.Descendants(Wpf + "Button").ToArray();
        Assert.NotEmpty(buttons);
        Assert.All(buttons, button => Assert.Contains(styles, key =>
            (string?)button.Attribute("Style") is { } style &&
            (style == $"{{StaticResource {key}}}" || style == $"{{DynamicResource {key}}}")));
    }

    private static void AssertNames(string file, string[] expected) =>
        Assert.Equal(expected, Load(file).Descendants().Attributes(Xaml + "Name").Select(a => a.Value).Distinct().Order(StringComparer.Ordinal));

    private static void AssertLabels(string file, string[] expected)
    {
        string[] properties = ["Content", "Text", "Header", "Title"];
        var labels = Load(file).Descendants().Attributes().Where(a => properties.Contains(a.Name.LocalName))
            .Select(a => a.Value).Where(value => !value.StartsWith('{')).Distinct().Order(StringComparer.Ordinal);
        Assert.Equal(expected, labels);
    }

    private static double Hue(Color color)
    {
        var max = Math.Max(color.R, Math.Max(color.G, color.B));
        var min = Math.Min(color.R, Math.Min(color.G, color.B));
        var chroma = max - min;
        if (chroma == 0)
            return 0;
        var hue = max == color.R ? (color.G - color.B) / (double)chroma :
            max == color.G ? (color.B - color.R) / (double)chroma + 2 : (color.R - color.G) / (double)chroma + 4;
        return (hue * 60 + 360) % 360;
    }

    private static Type DarkTitleBarType()
    {
        var type = typeof(Virgil.App.App).Assembly.GetType("Virgil.App.Themes.DarkTitleBar");
        Assert.NotNull(type);
        return type;
    }

    private static object? Invoke(MethodInfo method, object[] arguments)
    {
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static SolidColorBrush Brush(string key) => Assert.IsType<SolidColorBrush>(Application.Current.Resources[key]);
    private static string AppPath(string path) => Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", path);
    private static XDocument Load(string path) => XDocument.Load(AppPath(path));
    private static string Read(string path) => File.ReadAllText(AppPath(path));
}
