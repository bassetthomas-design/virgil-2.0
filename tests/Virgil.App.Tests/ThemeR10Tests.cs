using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;

namespace Virgil.Tests;

public sealed class ThemeR10Tests(ITestOutputHelper output)
{
    private const string Release = "Views/VirgilReleaseView.xaml";
    private const string Report = "Controls/BugReportPanel.xaml";
    private const string ErrorBinding = "{Binding ErrorText}";
    private const string ErrorVisibility = "{Binding HasError, Converter={StaticResource ErrorVisibility}}";
    private const string BodyStyle = "VirgilBodyText";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void Release_banner_rows_keep_spacing_when_wrapping()
    {
        var stack = Assert.Single(Load(Release).Elements(), e => e.Name == Presentation + "StackPanel");
        Assert.Equal(Presentation + "StackPanel", stack.Name);
        Assert.Equal("0", (string?)stack.Attribute("Margin"));
        var leaves = stack.Descendants().Where(element => !element.HasElements).ToArray();
        string?[] margins = ["0,0,12,4", "0,0,12,4", "0,0,12,4", "0,0,12,4", "0,0,0,4", "0,2,0,4", "0,0,12,4", "0,0,0,4", null];
        Assert.Equal(margins, leaves.Select(element => (string?)element.Attribute("Margin")).ToArray());
        Assert.Equal(Presentation + "TextBlock", leaves[^1].Name);
    }

    [Fact]
    public void Bug_report_failure_and_link_use_theme_styles()
    {
        var release = Load(Release);
        var report = Load(Report);
        string[] localOverrides = ["Foreground", "Background", "BorderBrush", "Fill", "Stroke",
            "FontSize", "FontWeight", "FontStyle", "FontFamily"];
        var violations = from file in new[] { (Path: Release, Root: release), (Path: Report, Root: report) }
                         from element in file.Root.DescendantsAndSelf()
                         from attribute in element.Attributes()
                         where localOverrides.Contains(attribute.Name.LocalName, StringComparer.Ordinal)
                            || attribute.Value.StartsWith('#')
                            || (element.Name == Presentation + "Button" && attribute.Name.LocalName == "Padding")
                         select $"{file.Path} — {element.Name.LocalName} — {attribute.Name}=\"{attribute.Value}\"";
        var overrides = violations.ToArray();
        Assert.True(overrides.Length == 0, $"Attributs locaux inattendus : {string.Join(" | ", overrides)}");
        var error = Assert.Single(report.Descendants(Presentation + "TextBlock"), IsError);
        AssertAttributes(error,
            ["Text=" + ErrorBinding, "Margin=0,6,0,4", "TextWrapping=Wrap",
                "Visibility=" + ErrorVisibility, "Style={StaticResource " + BodyStyle + "}"]);
        var field = Assert.Single(report.Descendants(Presentation + "TextBox"));
        AssertAttributes(field,
            ["Text={Binding FailedUrl, Mode=OneWay}", "IsReadOnly=True", "TextWrapping=Wrap",
                "HorizontalScrollBarVisibility=Disabled", "VerticalScrollBarVisibility=Disabled",
                "AutomationProperties.Name=Lien du signalement", "AutomationProperties.AutomationId=BugReportUrlText",
                "Visibility=" + ErrorVisibility]);

        Assert.Equal(
            ["Annuler le téléchargement", "Enregistrer ce réglage", "Mettre à jour", "Ouvrir la page de release",
                "Vérifier au démarrage (au plus une fois par 24 h)", "Vérifier les mises à jour de Virgil"],
            Labels(release));
        Assert.Equal(
            ["Lien du signalement", "Ouvre une page GitHub préremplie dans votre navigateur. Rien n'est envoyé sans vous.",
                "Signaler un problème", "Signaler un problème"],
            Labels(report));
    }

    [Fact, Trait("Category", "Windows")]
    public Task Rendered_bug_report_failure_uses_theme_styles_and_meets_contrast() => ThemeContrastTests.OnSta(async () =>
    {
        var runner = new LotGViewModelTests.Runner
        {
            Result = () => Task.FromResult(new Virgil.Core.Processes.ProcessLaunchResult(false, null))
        };
        var vm = LotGViewModelTests.Create(runner);
        LotGViewModelTests.Screen(vm, () => "Accueil");
        var type = typeof(Virgil.App.ViewModels.LongOperationViewModel).Assembly.GetType("Virgil.App.Controls.BugReportPanel");
        Assert.NotNull(type);
        var panel = Assert.IsAssignableFrom<UserControl>(Activator.CreateInstance(type, vm));
        var border = new Border
        {
            Width = 1000,
            Height = 420,
            Style = Assert.IsType<Style>(Application.Current.FindResource("VirgilHudCard")),
            Child = panel
        };
        void Layout()
        {
            border.Measure(new Size(1000, 420));
            border.Arrange(new Rect(0, 0, 1000, 420));
            border.UpdateLayout();
        }

        Layout();
        Assert.Empty(runner.Launches);
        await LotGViewModelTests.Command(vm).ExecuteAsync(null);
        Layout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Single(runner.Launches);

        var texts = Descendants<TextBlock>(panel).ToArray();
        var error = Assert.Single(texts, text =>
            text.Text.ReplaceLineEndings("\n") == LotGLinkTests.Failure.ReplaceLineEndings("\n"));
        Assert.Equal(Visibility.Visible, error.Visibility);
        Assert.Same(Application.Current.FindResource(BodyStyle), error.Style);
        Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(error.Foreground).Color);

        var field = Assert.Single(Descendants<TextBox>(panel));
        Assert.Equal(Visibility.Visible, field.Visibility);
        Assert.Same(DependencyProperty.UnsetValue, field.ReadLocalValue(FrameworkElement.StyleProperty));
        var fieldBackground = Assert.IsType<SolidColorBrush>(field.Background).Color;
        Assert.Equal(Color.FromRgb(28, 28, 28), fieldBackground);
        Assert.Equal(Colors.White, Assert.IsType<SolidColorBrush>(field.Foreground).Color);
        Assert.Equal(Color.FromRgb(45, 45, 45), Assert.IsType<SolidColorBrush>(border.Background).Color);

        var samples = texts.Where(text => text.Visibility == Visibility.Visible).Select(text =>
            MeasureContrast(text.Text, Assert.IsType<SolidColorBrush>(text.Foreground).Color, FirstOpaqueBackground(text)))
            .Append(MeasureContrast(field.Text, Assert.IsType<SolidColorBrush>(field.Foreground).Color, fieldBackground))
            .OrderBy(sample => sample.Ratio).ToArray();
        var minimum = samples[0];
        output.WriteLine($"Contraste minimum : {minimum.Ratio:F2}:1 — {minimum.Text} — {minimum.Foreground} sur {minimum.Background}");
        foreach (var sample in samples)
        {
            Assert.True(sample.Ratio >= 4.5,
                $"Contraste attendu ≥ 4,5:1 pour « {sample.Text} », observé {sample.Ratio:F2}:1 ({sample.Foreground} sur {sample.Background}).");
        }
    });

    [Fact]
    public void Release_and_bug_report_actions_are_unchanged()
    {
        var release = Load(Release);
        var report = Load(Report);
        AssertTree(release,
            [
                ("UserControl", ["x:Class=Virgil.App.Views.VirgilReleaseView"]),
                ("UserControl/UserControl.Resources", []),
                ("UserControl/UserControl.Resources/BooleanToVisibilityConverter", ["x:Key=ReleaseVisibility"]),
                ("UserControl/StackPanel", ["Margin=0"]),
                ("UserControl/StackPanel/WrapPanel", []),
                ("UserControl/StackPanel/WrapPanel/TextBlock", ["Style={StaticResource VirgilHudSecondaryText}", "Text={Binding CurrentVersion}", "VerticalAlignment=Center"]),
                ("UserControl/StackPanel/WrapPanel/Button", ["Style={StaticResource VirgilSecondaryButton}", "Content=Vérifier les mises à jour de Virgil", "Command={Binding CheckCommand}"]),
                ("UserControl/StackPanel/WrapPanel/Button", ["Style={StaticResource VirgilSecondaryButton}", "Content=Mettre à jour", "Command={Binding InstallUpdateCommand}", "Visibility={Binding IsUpdateOffered, Converter={StaticResource ReleaseVisibility}}"]),
                ("UserControl/StackPanel/WrapPanel/Button", ["Style={StaticResource VirgilSecondaryButton}", "Content=Annuler le téléchargement", "Command={Binding CancelUpdateDownloadCommand}", "Visibility={Binding IsDownloading, Converter={StaticResource ReleaseVisibility}}"]),
                ("UserControl/StackPanel/WrapPanel/Button", ["Style={StaticResource VirgilSecondaryButton}", "Content=Ouvrir la page de release", "Command={Binding OpenReleaseCommand}", "Visibility={Binding IsReleasePageOffered, Converter={StaticResource ReleaseVisibility}}"]),
                ("UserControl/StackPanel/TextBlock", ["Style={StaticResource VirgilHudSecondaryText}", "Text={Binding Status}", "TextWrapping=Wrap"]),
                ("UserControl/StackPanel/WrapPanel", []),
                ("UserControl/StackPanel/WrapPanel/CheckBox", ["Content=Vérifier au démarrage (au plus une fois par 24 h)", "IsChecked={Binding CheckAtStartup}", "VerticalAlignment=Center"]),
                ("UserControl/StackPanel/WrapPanel/Button", ["Style={StaticResource VirgilSecondaryButton}", "Content=Enregistrer ce réglage", "Command={Binding SavePreferenceCommand}"]),
                ("UserControl/StackPanel/TextBlock", ["Style={StaticResource VirgilHudSecondaryText}", "Text={Binding SettingsStatus}", "TextWrapping=Wrap"])
            ]);
        AssertTree(report,
            [
                ("UserControl", ["x:Class=Virgil.App.Controls.BugReportPanel"]),
                ("UserControl/UserControl.Resources", []),
                ("UserControl/UserControl.Resources/BooleanToVisibilityConverter", ["x:Key=ErrorVisibility"]),
                ("UserControl/StackPanel", ["Margin=0,6,0,0"]),
                ("UserControl/StackPanel/Grid", []),
                ("UserControl/StackPanel/Grid/Grid.ColumnDefinitions", []),
                ("UserControl/StackPanel/Grid/Grid.ColumnDefinitions/ColumnDefinition", ["Width=Auto"]),
                ("UserControl/StackPanel/Grid/Grid.ColumnDefinitions/ColumnDefinition", ["Width=*"]),
                ("UserControl/StackPanel/Grid/Button", ["Content=Signaler un problème", "Style={StaticResource VirgilSecondaryButton}", "Command={Binding OpenCommand}", "AutomationProperties.Name=Signaler un problème", "AutomationProperties.AutomationId=BugReportButton"]),
                ("UserControl/StackPanel/Grid/TextBlock", ["Grid.Column=1", "Margin=12,0,0,0", "VerticalAlignment=Center", "TextWrapping=Wrap", "Style={StaticResource VirgilHudSecondaryText}", "Text=Ouvre une page GitHub préremplie dans votre navigateur. Rien n'est envoyé sans vous."]),
                ("UserControl/StackPanel/TextBlock", ["Text={Binding ErrorText}", "Margin=0,6,0,4", "TextWrapping=Wrap", "Visibility={Binding HasError, Converter={StaticResource ErrorVisibility}}"]),
                ("UserControl/StackPanel/TextBox", ["Text={Binding FailedUrl, Mode=OneWay}", "IsReadOnly=True", "TextWrapping=Wrap", "HorizontalScrollBarVisibility=Disabled", "VerticalScrollBarVisibility=Disabled", "AutomationProperties.Name=Lien du signalement", "AutomationProperties.AutomationId=BugReportUrlText", "Visibility={Binding HasError, Converter={StaticResource ErrorVisibility}}"])
            ]);

        var attributes = release.DescendantsAndSelf().Concat(report.DescendantsAndSelf())
            .SelectMany(element => element.Attributes()).ToArray();
        string[] commands = ["{Binding CheckCommand}", "{Binding InstallUpdateCommand}", "{Binding CancelUpdateDownloadCommand}", "{Binding OpenReleaseCommand}",
            "{Binding SavePreferenceCommand}", "{Binding OpenCommand}"];
        Assert.Equal(commands, attributes.Where(attribute => attribute.Name == "Command")
            .Select(attribute => attribute.Value).ToArray());
        Assert.DoesNotContain(attributes, attribute => attribute.Name.LocalName == "Click" || attribute.Name == Xaml + "Name");
    }

    [Fact]
    public void Header_banner_keeps_virgil_faces_untouched()
    {
        var main = Load("MainWindow.xaml");
        var faces = main.Descendants().Where(element => element.Name.LocalName == "VirgilCoreControl").ToArray();
        Assert.Equal(3, faces.Length);
        Assert.Equal("VirgilCore", (string?)faces[0].Attribute(Xaml + "Name"));
        foreach (var root in new[] { Load(Release), Load(Report), main })
        {
            Assert.DoesNotContain(root.Descendants(Presentation + "DataTemplate"),
                element => ((string?)element.Attribute("DataType"))?.Contains("String", StringComparison.Ordinal) == true);
        }

        foreach (var root in new[] { Load(Release), Load(Report) })
        {
            Assert.DoesNotContain(root.Descendants(), element => element.Name.LocalName == "VirgilCoreControl");
            var values = root.DescendantsAndSelf().SelectMany(element => element.Attributes().Select(attribute => attribute.Value))
                .Concat(root.DescendantNodes().OfType<XText>().Select(text => text.Value));
            Assert.DoesNotContain(values, value => value.Contains("retour", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static XElement Load(string path) =>
        XElement.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", path));

    private static bool IsError(XElement element) => (string?)element.Attribute("Text") == ErrorBinding;

    private static string[] Labels(XElement root)
    {
        string[] names = ["Content", "Text", "Header", "Title", "AutomationProperties.Name"];
        return root.DescendantsAndSelf().SelectMany(element => element.Attributes())
            .Where(attribute => names.Contains(attribute.Name.LocalName, StringComparer.Ordinal) && !attribute.Value.StartsWith('{'))
            .Select(attribute => attribute.Value).OrderBy(value => value, StringComparer.Ordinal).ToArray();
    }

    private static void AssertTree(XElement root, (string Path, string[] Attributes)[] expected)
    {
        var elements = root.DescendantsAndSelf().ToArray();
        Assert.Equal(expected.Select(entry => entry.Path).ToArray(),
            elements.Select(element => string.Join("/", element.AncestorsAndSelf().Reverse().Select(node => node.Name.LocalName))).ToArray());
        foreach (var (element, entry) in elements.Zip(expected))
        {
            Assert.Equal(Presentation + entry.Path[(entry.Path.LastIndexOf('/') + 1)..], element.Name);
            string[] ignored = [];
            if (root.Attribute(Xaml + "Class")?.Value == "Virgil.App.Views.VirgilReleaseView"
                && !element.HasElements && (string?)element.Attribute("Text") != "{Binding SettingsStatus}")
            {
                ignored = ["Margin"];
            }
            else if (IsError(element) || element.Name == Presentation + "TextBox")
            {
                ignored = ["Foreground", "Background", "Style"];
            }
            AssertAttributes(element, entry.Attributes, ignored);
        }
    }

    private static void AssertAttributes(XElement element, string[] expected, params string[] ignored)
    {
        var actual = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration)
            .Where(attribute => !ignored.Contains(attribute.Name.LocalName, StringComparer.Ordinal))
            .Select(attribute => $"{(attribute.Name.Namespace == Xaml ? "x:" + attribute.Name.LocalName : attribute.Name.ToString())}={attribute.Value}");
        Assert.Equal(expected.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            actual.OrderBy(value => value, StringComparer.Ordinal).ToArray());
    }

    private static (string Text, Color Foreground, Color Background, double Ratio) MeasureContrast(
        string text, Color foreground, Color background) =>
        (text.ReplaceLineEndings("\n"), foreground, background, ContrastChecker.Ratio(foreground, background));

    private static Color FirstOpaqueBackground(TextBlock text)
    {
        for (DependencyObject? node = text; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            var background = node switch
            {
                TextBlock block => block.Background,
                Border border => border.Background,
                Panel panel => panel.Background,
                Control control => control.Background,
                _ => null
            };
            if (background is SolidColorBrush { Opacity: 1, Color.A: 255 } brush)
                return brush.Color;
        }

        throw new InvalidOperationException($"Fond opaque attendu pour « {text.Text} », aucun fond opaque observé.");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); if (child is T typed) yield return typed;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
