using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR11Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Help = "Sélectionnez une entrée pour modifier son autorisation. Les tâches planifiées restent en lecture seule. Toute modification nécessite votre confirmation, une sauvegarde vérifiée et un point de restauration.";
    private const string Acceptance = "J’ai compris les effets et je confirme cette modification.";
    private const string OverlayVisibility = "{Binding IsConfirmationOpen, Converter={StaticResource BoolVisibility}}";
    private const string Scrim = "{DynamicResource App.OverlayScrimBrush}";
    private const string Card = "{StaticResource VirgilOverlayCard}";
    private const string SecondaryText = "{DynamicResource VirgilHudSecondaryText}";

    [Fact]
    public void Startup_page_actions_share_one_wrapping_row()
    {
        var dock = Assert.Single(Startup().Descendants(Wpf + "DockPanel"));
        var header = Assert.Single(dock.Elements(Wpf + "StackPanel"), e => Value(e, "DockPanel.Dock") == "Top");
        Assert.Equal(new[] { "TextBlock", "TextBlock", "TextBlock", "WrapPanel" }, header.Elements().Select(e => e.Name.LocalName));
        var row = Assert.Single(header.Elements(Wpf + "WrapPanel"));
        Assert.Equal("0,12,0,4", Value(row, "Margin"));
        Assert.All(row.Elements(), element => Assert.Equal(Wpf + "Button", element.Name));
        Assert.Equal(new[] { "Actualiser", "Activer", "Désactiver", "Restaurer la dernière modification" },
            row.Elements().Select(e => Value(e, "Content")));
        Assert.Equal(new[] { "0,0,8,8", "0,0,8,8", "0,0,8,8", "0,0,0,8" }, row.Elements().Select(e => Value(e, "Margin")));
        Assert.Null(row.Elements().First().Attribute("HorizontalAlignment"));
        Assert.DoesNotContain(header.Descendants(Wpf + "StackPanel"), e => Value(e, "Orientation") == "Horizontal");
        var details = Assert.Single(dock.Elements(Wpf + "TextBlock"), e => Value(e, "Text") == "{Binding SelectionDetails}");
        Assert.Equal("Top", Value(details, "DockPanel.Dock"));
        Assert.Equal("0,0,0,12", Value(details, "Margin"));
    }

    [Fact]
    public void Startup_texts_and_buttons_use_named_theme_styles()
    {
        var view = Startup();
        var attributes = view.Descendants().Attributes().ToArray();
        var invalid = attributes.Where(a => a.Name.LocalName is "Foreground" or "BorderBrush" or "Fill" or "Stroke"
                or "FontSize" or "FontWeight" or "FontStyle" or "FontFamily"
            || a.Value.StartsWith('#')
            || (a.Name.LocalName == "Padding" && a.Parent?.Name == Wpf + "Button")
            || (a.Name.LocalName == "Background" && (a.Parent?.Name != Wpf + "Grid" || a.Value != Scrim)));
        Assert.True(!invalid.Any(), string.Join(Environment.NewLine, invalid.Select(a => $"{a.Parent?.Name.LocalName} {a}")));
        var background = Assert.Single(attributes, a => a.Name.LocalName == "Background");
        Assert.Equal(Scrim, background.Value);
        var texts = view.Descendants(Wpf + "TextBlock").ToArray();
        Assert.Equal(new[] { "{StaticResource VirgilPageTitle}", SecondaryText, SecondaryText, SecondaryText, SecondaryText, SecondaryText,
            "{StaticResource VirgilSubtitle}", "{DynamicResource VirgilBodyText}" }, texts.Select(e => Value(e, "Style")));
        Assert.All(texts.Where(text => Value(text, "Text") != "{Binding DetailsText}"), text => Assert.Null(text.Attribute("TextWrapping")));
        var buttons = view.Descendants(Wpf + "Button").ToArray();
        var confirm = Assert.Single(buttons, b => Value(b, "Content") == "Confirmer");
        Assert.Equal("{DynamicResource VirgilPrimaryButton}", Value(confirm, "Style"));
        Assert.Equal(6, buttons.Length);
        Assert.All(buttons.Where(b => b != confirm), b => Assert.Equal("{DynamicResource VirgilSecondaryButton}", Value(b, "Style")));
    }

    [Fact]
    public void Startup_confirmation_card_sits_on_a_scrim()
    {
        var view = Startup();
        var scrim = Assert.Single(view.Descendants(Wpf + "Grid"), g => Value(g, "Background") == Scrim);
        Assert.Same(Assert.Single(view.Root!.Elements(Wpf + "Grid")), scrim.Parent);
        AssertAttributes(scrim, [
            "Panel.ZIndex=20", $"Background={Scrim}", "KeyboardNavigation.TabNavigation=Cycle", $"Visibility={OverlayVisibility}"
        ]);
        var card = Assert.Single(scrim.Elements());
        Assert.Equal(Wpf + "Border", card.Name);
        AssertAttributes(card, [
            $"Style={Card}", "MaxWidth=640", "Margin=12", "VerticalAlignment=Center", $"Visibility={OverlayVisibility}"
        ]);
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_startup_view_uses_theme_text_colors_and_meets_contrast() => ThemeContrastTests.OnSta(async () =>
    {
        var document = Startup();
        document.Root!.Attribute(Xaml + "Class")?.Remove();
        document.Root!.Attribute("Loaded")?.Remove();
        var content = (FrameworkElement)XamlReader.Parse(document.ToString());
        var window = new Window
        {
            Content = content,
            Width = 1280,
            Height = 720,
            Background = (Brush)Application.Current.FindResource("App.BackgroundBrush"),
            Foreground = (Brush)Application.Current.FindResource("App.TextPrimaryBrush"),
            FontFamily = new FontFamily("Segoe UI"),
            ShowInTaskbar = false
        };
        try
        {
            window.Show();
            content.Measure(new Size(1280, 720));
            content.Arrange(new Rect(0, 0, 1280, 720));
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var blocks = Descendants<TextBlock>(content).Where(IsVisibleText).ToArray();
            AssertForeground(blocks, Help, Color.FromRgb(197, 197, 197));
            AssertForeground(blocks, "Démarrage", Colors.White);
            AssertForeground(blocks, "Confirmer la modification du démarrage", Colors.White);

            var scrim = Assert.Single(Descendants<Grid>(content), grid => grid.IsVisible
                && grid.Background is SolidColorBrush brush && brush.Color == Color.FromArgb(153, 0, 0, 0));
            Assert.Equal(20, Panel.GetZIndex(scrim));
            var card = Assert.IsType<Border>(Assert.Single(scrim.Children.Cast<UIElement>()));
            Assert.True(card.IsVisible);
            Assert.Same(Application.Current.FindResource("VirgilOverlayCard"), card.Style);

            var measurements = blocks.Select(Measure).OrderBy(measurement => measurement.Ratio).ToArray();
            output.WriteLine($"Contraste minimum rendu : {measurements[0].Message}");
            Assert.All(measurements, measurement => Assert.True(measurement.Ratio >= 4.5, measurement.Message));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Startup_bindings_commands_and_labels_are_unchanged()
    {
        var view = Startup();
        var root = view.Root!;
        Assert.Equal("Virgil.App.Views.StartupView", (string?)root.Attribute(Xaml + "Class"));
        Assert.Equal("View_Loaded", Value(root, "Loaded"));
        var grid = Assert.Single(root.Elements(Wpf + "Grid"));
        Assert.Equal("24", Value(grid, "Margin"));
        var converter = Assert.Single(view.Descendants(Wpf + "BooleanToVisibilityConverter"));
        Assert.Equal("BoolVisibility", (string?)converter.Attribute(Xaml + "Key"));
        Assert.Same(Assert.Single(grid.Elements(Wpf + "Grid.Resources")), converter.Parent);

        var buttons = view.Descendants(Wpf + "Button").ToArray();
        string[] expectedButtons =
        [
            "Actualiser|{Binding RefreshCommand}|||",
            "Activer|{Binding EnableCommand}|{Binding SelectionDetails}|True|",
            "Désactiver|{Binding DisableCommand}|{Binding SelectionDetails}|True|",
            "Restaurer la dernière modification|{Binding RestoreCommand}|{Binding RestoreHint}|True|",
            "Confirmer|{Binding ConfirmCommand}|||{Binding ConfirmationAccepted}",
            "Annuler|{Binding CancelConfirmationCommand}|||"
        ];
        Assert.Equal(expectedButtons.OrderBy(s => s, StringComparer.Ordinal),
            buttons.Select(b => string.Join("|", Value(b, "Content"), Value(b, "Command"), Value(b, "ToolTip"),
                Value(b, "ToolTipService.ShowOnDisabled"), Value(b, "IsEnabled"))).OrderBy(s => s, StringComparer.Ordinal));
        var commands = view.Descendants().Attributes("Command");
        Assert.Equal(buttons.Select(b => Value(b, "Command")).OrderBy(s => s, StringComparer.Ordinal),
            commands.Select(a => a.Value).OrderBy(s => s, StringComparer.Ordinal));

        var dataGrids = view.Descendants(Wpf + "DataGrid").ToArray();
        Assert.Equal(2, dataGrids.Length);
        var main = Assert.Single(dataGrids, grid => Value(grid, "ItemsSource") == "{Binding Rows}");
        var microsoft = Assert.Single(dataGrids, grid => Value(grid, "ItemsSource") == "{Binding MicrosoftTaskRows}");
        AssertGrid(main, "Rows", "SelectedRow");
        AssertGrid(microsoft, "MicrosoftTaskRows", "SelectedMicrosoftRow");

        void AssertGrid(XElement dataGrid, string items, string selection)
        {
            AssertAttributes(dataGrid, [
                $"ItemsSource={{Binding {items}}}", $"SelectedItem={{Binding {selection}}}", "AutoGenerateColumns=False",
                "IsReadOnly=True", "CanUserAddRows=False", "RowDetailsVisibilityMode=VisibleWhenSelected"
            ]);
            var columns = Assert.Single(dataGrid.Elements(Wpf + "DataGrid.Columns")).Elements().ToArray();
            Assert.All(columns, column => Assert.Equal(Wpf + "DataGridTextColumn", column.Name));
            Assert.Equal(new[] { "Nom|{Binding Name}|*", "État|{Binding StateText}|2*",
                    "Recommandation|{Binding RecommendationText}|*", "Impact estimé|{Binding ImpactText}|*" },
                columns.Select(c => string.Join("|", Value(c, "Header"), Value(c, "Binding"), Value(c, "Width"))));
        }

        var checkBox = Assert.Single(view.Descendants(Wpf + "CheckBox"));
        Assert.Equal(Acceptance, Value(checkBox, "Content"));
        Assert.Equal("{Binding ConfirmationAccepted}", Value(checkBox, "IsChecked"));
        foreach (var binding in new[] { "{Binding Status}", "{Binding SelectionDetails}", "{Binding ConfirmationText}" })
            Assert.Single(view.Descendants(Wpf + "TextBlock"), e => Value(e, "Text") == binding);
        var card = Assert.Single(view.Descendants(Wpf + "Border"), b => Value(b, "Style") == Card);
        Assert.Equal(OverlayVisibility, Value(card, "Visibility"));
        var attributes = view.Descendants().Attributes().ToArray();
        Assert.DoesNotContain(attributes, a => a.Name == Xaml + "Name" || a.Name.LocalName == "Click"
            || a.Name.LocalName.StartsWith("AutomationProperties.", StringComparison.Ordinal));

        string[] labels = [
            "Activer", "Actualiser", "Annuler", "Confirmer", "Confirmer la modification du démarrage",
            "Démarrage", "Désactiver", "Impact estimé", Acceptance, "Nom", "Recommandation", "Restaurer la dernière modification",
            Help, "État"
        ];
        Assert.Equal(labels.OrderBy(s => s, StringComparer.Ordinal), attributes
            .Where(a => (a.Name.LocalName is "Content" or "Text" or "Header" or "Title") && !a.Value.StartsWith('{'))
            .Where(a => a.Name.LocalName != "Header" || !a.Parent!.Ancestors(Wpf + "DataGrid").Contains(microsoft))
            .Select(a => a.Value).OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void Startup_view_keeps_no_menu_no_face_and_no_back_button()
    {
        var view = Startup();
        string[] forbidden = ["VirgilCoreControl", "ComboBox", "ContextMenu", "Menu", "MenuItem", "TabControl", "Popup"];
        Assert.DoesNotContain(view.Descendants(), e => forbidden.Contains(e.Name.LocalName));
        Assert.DoesNotContain(view.Descendants().Attributes(), a => a.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(view.DescendantNodes().OfType<XText>(), t => t.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        var faces = XDocument.Load(AppPath("MainWindow.xaml")).Descendants().Where(e => e.Name.LocalName == "VirgilCoreControl").ToArray();
        Assert.Equal(3, faces.Length);
        Assert.Equal("VirgilCore", (string?)faces[0].Attribute(Xaml + "Name"));
    }

    private static string AppPath(string path) => Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", path);
    private static XDocument Startup() => XDocument.Load(AppPath("Views/StartupView.xaml"));
    private static string? Value(XElement element, string attribute) => (string?)element.Attribute(attribute);

    private static void AssertAttributes(XElement element, string[] expected)
    {
        Assert.Equal(expected.OrderBy(s => s, StringComparer.Ordinal),
            element.Attributes().Select(a => $"{a.Name}={a.Value}").OrderBy(s => s, StringComparer.Ordinal));
    }

    private static void AssertForeground(TextBlock[] blocks, string text, Color expected)
    {
        var block = Assert.Single(blocks, b => b.Text.ReplaceLineEndings("\n") == text.ReplaceLineEndings("\n"));
        Assert.Equal(expected, Assert.IsType<SolidColorBrush>(block.Foreground).Color);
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
}
