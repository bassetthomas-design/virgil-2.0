using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;
using static Virgil.Tests.TestRepositoryRoot;

namespace Virgil.Tests;

public sealed class ThemeR12Tests(ITestOutputHelper output)
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string Introduction = "État en lecture seule. Un ping sans réponse ne signifie pas forcément une panne.";

    [Fact]
    public void Network_page_actions_share_one_wrapping_row()
    {
        var root = LoadNetwork();
        var row = Assert.Single(root.Descendants(Wpf + "WrapPanel"));
        Assert.Equal("0,12,0,4", (string?)row.Attribute("Margin"));
        var buttons = row.Elements().ToArray();
        Assert.Equal(new[] { "Button", "Button" }, buttons.Select(button => button.Name.LocalName));
        Assert.Equal(
            new (string?, string?, string?)[]
            {
                ("Actualiser", "{Binding RefreshCommand}", "0,0,8,8"),
                ("Ouvrir Réparation", "{Binding OpenRepairCommand}", "0,0,0,8")
            },
            buttons.Select(button => ((string?)button.Attribute("Content"), (string?)button.Attribute("Command"), (string?)button.Attribute("Margin"))));
        Assert.All(buttons, button => Assert.Null(button.Attribute("HorizontalAlignment")));
        var children = ContentPanel(root).Elements().ToArray();
        Assert.Equal(new[] { "TextBlock", "TextBlock", "WrapPanel", "TextBlock", "ItemsControl", "TextBlock", "TextBlock", "TextBlock", "TextBlock" },
            children.Select(child => child.Name.LocalName));
        Assert.Same(row, children[2]);
    }

    [Fact]
    public void Network_page_texts_and_buttons_use_named_theme_styles()
    {
        var root = LoadNetwork();
        string[] forbidden = ["Foreground", "Background", "BorderBrush", "Fill", "Stroke", "FontSize", "FontWeight", "FontStyle", "FontFamily"];
        var invalid = root.DescendantsAndSelf().Attributes()
            .Where(attribute => forbidden.Contains(attribute.Name.LocalName)
                || attribute.Value.StartsWith('#')
                || (attribute.Parent?.Name == Wpf + "Button" && attribute.Name.LocalName == "Padding"))
            .Select(attribute => $"{attribute.Parent?.Name.LocalName} {attribute.Name.LocalName}=\"{attribute.Value}\"")
            .ToArray();
        Assert.True(invalid.Length == 0, $"Attributs locaux interdits : {string.Join(", ", invalid)}");
        var blocks = root.Descendants(Wpf + "TextBlock").ToArray();
        Assert.Equal(new[]
        {
            "{DynamicResource VirgilPageTitle}",
            "{DynamicResource VirgilHudSecondaryText}",
            "{DynamicResource VirgilHudSecondaryText}",
            "{DynamicResource VirgilBodyText}",
            "{DynamicResource VirgilBodyText}",
            "{DynamicResource VirgilBodyText}",
            "{DynamicResource VirgilBodyText}"
        }, blocks.Where(block => !block.Ancestors(Wpf + "DataTemplate").Any()).Select(block => (string?)block.Attribute("Style")));
        Assert.Equal(new[] { "{DynamicResource VirgilSecondaryButton}", "{DynamicResource VirgilSecondaryButton}" },
            root.Descendants(Wpf + "Button").Select(button => (string?)button.Attribute("Style")));
        Assert.All(blocks, block => Assert.Null(block.Attribute("TextWrapping")));
    }

    [Fact]
    public void Network_adapter_texts_use_named_theme_styles()
    {
        var root = LoadNetwork();
        var items = Assert.Single(root.Descendants(Wpf + "ItemsControl"));
        var itemTemplate = Assert.Single(items.Elements(Wpf + "ItemsControl.ItemTemplate"));
        var template = Assert.Single(root.Descendants(Wpf + "DataTemplate"));
        Assert.Same(itemTemplate, template.Parent);
        var panel = Assert.Single(template.Elements(Wpf + "StackPanel"));
        Assert.Equal("0,8", (string?)panel.Attribute("Margin"));
        var blocks = panel.Elements(Wpf + "TextBlock").ToArray();
        Assert.Equal(new[]
        {
            "{DynamicResource VirgilBodyStrong}",
            "{DynamicResource VirgilHudSecondaryText}",
            "{DynamicResource VirgilHudSecondaryText}",
            "{DynamicResource VirgilHudSecondaryText}",
            "{DynamicResource VirgilHudSecondaryText}"
        }, blocks.Select(block => (string?)block.Attribute("Style")));
        Assert.Equal(new[]
        {
            "{Binding Name}",
            "{Binding State}",
            "{Binding Addresses, StringFormat=Adresses IP : {0}}",
            "{Binding Gateway, StringFormat=Passerelle : {0}}",
            "{Binding Dns, StringFormat=DNS : {0}}"
        }, blocks.Select(block => (string?)block.Attribute("Text")));
        Assert.Empty(root.DescendantsAndSelf().Attributes("FontWeight"));
    }

    [Fact]
    [Trait("Category", "Windows")]
    public Task Rendered_network_view_uses_theme_text_colors_and_meets_contrast() => ThemeContrastTests.OnSta(async () =>
    {
        var content = (FrameworkElement)XamlReader.Parse(PrepareNetworkXaml());
        var window = Show(content);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var blocks = Descendants<TextBlock>(content).Where(IsVisibleText).ToArray();
            var title = Assert.Single(blocks, block => block.Text.ReplaceLineEndings("\n") == "Réseau".ReplaceLineEndings("\n"));
            Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(title.Foreground).Color);
            Assert.Equal((double)Application.Current.FindResource("App.FontSize.Title"), title.FontSize);
            var introduction = Assert.Single(blocks, block => block.Text.ReplaceLineEndings("\n") == Introduction.ReplaceLineEndings("\n"));
            Assert.Equal(Color.FromRgb(0xC5, 0xC5, 0xC5), Assert.IsType<SolidColorBrush>(introduction.Foreground).Color);
            var scrim = Assert.IsType<SolidColorBrush>(Application.Current.FindResource("App.OverlayScrimBrush"));
            Assert.DoesNotContain(Descendants<DependencyObject>(window), node =>
                Background(node) is SolidColorBrush brush && brush.Color == scrim.Color && brush.Opacity == scrim.Opacity);
            var measurements = blocks.Select(Measure).OrderBy(measurement => measurement.Ratio).ToArray();
            output.WriteLine($"Contraste minimum Réseau : {measurements[0].Message}");
            Assert.All(measurements, measurement => Assert.True(measurement.Ratio >= 4.5, measurement.Message));
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Network_bindings_commands_and_labels_are_unchanged()
    {
        var root = LoadNetwork();
        Assert.Equal("Virgil.App.Views.NetworkView", (string?)root.Attribute(Xaml + "Class"));
        Assert.Null(root.Attribute("Loaded"));
        Assert.Equal("Auto", (string?)Assert.Single(root.Elements(Wpf + "ScrollViewer")).Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("20", (string?)ContentPanel(root).Attribute("Margin"));

        var attributes = root.DescendantsAndSelf().Attributes().ToArray();
        var commands = new[] { "{Binding RefreshCommand}", "{Binding OpenRepairCommand}" };
        Assert.Equal(new (string?, string?)[] { ("Actualiser", commands[0]), ("Ouvrir Réparation", commands[1]) },
            root.Descendants(Wpf + "Button").Select(button => ((string?)button.Attribute("Content"), (string?)button.Attribute("Command"))));
        Assert.All(commands, command => Assert.Single(attributes, attribute => attribute.Name == "Command" && attribute.Value == command));
        Assert.Equal("{Binding Snapshot.Adapters}", (string?)Assert.Single(root.Descendants(Wpf + "ItemsControl")).Attribute("ItemsSource"));
        string[] bindings =
        [
            "{Binding Status}",
            "{Binding Snapshot.GatewayLatency, StringFormat=Latence passerelle : {0}}",
            "{Binding Snapshot.InternetLatency, StringFormat=Latence 1.1.1.1 : {0}}",
            "{Binding Snapshot.DnsTest}",
            "{Binding Snapshot.Connections}"
        ];
        Assert.All(bindings, binding => Assert.Single(attributes, attribute => attribute.Name == "Text" && attribute.Value == binding));
        Assert.DoesNotContain(attributes, attribute => attribute.Name == Xaml + "Name" || attribute.Name.LocalName == "Click"
            || attribute.Name.LocalName.StartsWith("AutomationProperties.", StringComparison.Ordinal));

        var labels = attributes.Where(attribute => (attribute.Name.LocalName is "Content" or "Text" or "Header" or "Title")
                && !attribute.Value.StartsWith('{'))
            .Select(attribute => attribute.Value).OrderBy(label => label, StringComparer.Ordinal);
        Assert.Equal(new[] { "Actualiser", "Ouvrir Réparation", "Réseau", Introduction }, labels);
    }

    [Fact]
    public void Network_view_keeps_no_menu_no_overlay_no_face_and_no_back_button()
    {
        var root = LoadNetwork();
        string[] forbidden = ["VirgilCoreControl", "ComboBox", "Expander", "ContextMenu", "Menu", "MenuItem", "TabControl", "Popup", "VirgilOverlayCard"];
        Assert.DoesNotContain(root.DescendantsAndSelf(), node => forbidden.Contains(node.Name.LocalName));
        var attributes = root.DescendantsAndSelf().Attributes().ToArray();
        Assert.DoesNotContain(attributes, attribute => attribute.Name.LocalName == "Panel.ZIndex"
            || (attribute.Name.LocalName == "Background" && attribute.Value == "{DynamicResource App.OverlayScrimBrush}"));
        Assert.DoesNotContain(attributes, attribute => attribute.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(root.DescendantNodes().OfType<XText>(), text => text.Value.Contains("retour", StringComparison.OrdinalIgnoreCase));

        var faces = XDocument.Load(AppPath("MainWindow.xaml")).Descendants().Where(node => node.Name.LocalName == "VirgilCoreControl").ToArray();
        Assert.Equal(3, faces.Length);
        Assert.Equal("VirgilCore", (string?)faces[0].Attribute(Xaml + "Name"));
    }

    private static string AppPath(string path) => Path.Combine(FindRepositoryRoot(), "src", "Virgil.App", path);

    private static XElement LoadNetwork() => XDocument.Load(AppPath("Views/NetworkView.xaml")).Root!;

    private static XElement ContentPanel(XElement root) =>
        Assert.Single(Assert.Single(root.Elements(Wpf + "ScrollViewer")).Elements(Wpf + "StackPanel"));

    private static string PrepareNetworkXaml()
    {
        var root = LoadNetwork();
        root.Attribute(Xaml + "Class")?.Remove();
        return root.ToString();
    }

    private static Brush? Background(DependencyObject node) => node switch
    {
        Border border => border.Background,
        Panel panel => panel.Background,
        Control control => control.Background,
        TextBlock block => block.Background,
        _ => null
    };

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
}
