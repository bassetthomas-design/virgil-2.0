using System.IO;
using System.Xml.Linq;
using Xunit;

namespace Virgil.Tests;

public sealed class ThemeR14Tests
{
    private const string WarningFile = "AlphaWarningWindow.xaml";
    private const string ProgressFile = "Controls/OperationProgressPanel.xaml";
    private const string PrimaryBrush = "{DynamicResource App.TextPrimaryBrush}";
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Fact]
    public void Alpha_warning_text_uses_theme_body_large_size()
    {
        var window = Load(WarningFile);
        var warning = Assert.Single(window.Descendants(Wpf + "TextBlock"),
            block => Value(block, "Text")?.Contains("WarningText", StringComparison.Ordinal) == true);

        Assert.NotEqual("16", Value(warning, "FontSize"));
        AssertAttribute(warning, "FontSize", "{StaticResource App.FontSize.BodyLarge}");
        Assert.Null(warning.Attribute("Style"));
        AssertAttribute(warning, "TextWrapping", "Wrap");
        AssertAttribute(warning, "Margin", "0,0,0,20");
        AssertAttribute(window, "Background", "{DynamicResource App.BackgroundBrush}");
        AssertAttribute(window, "Foreground", PrimaryBrush);
        AssertAttribute(window, "FontFamily", "{DynamicResource App.FontFamily}");
    }

    [Fact]
    public void Progress_panel_text_uses_theme_primary_brush()
    {
        var panel = Load(ProgressFile);
        string[] literalWhites = ["White", "#FFFFFF", "#fff"];
        Assert.DoesNotContain(panel.DescendantsAndSelf().Attributes("Foreground"),
            attribute => literalWhites.Contains(Normalize(attribute.Value), StringComparer.OrdinalIgnoreCase));

        var foregrounds = panel.Descendants(Wpf + "TextBlock").Attributes("Foreground").ToArray();
        Assert.Equal(7, foregrounds.Length);
        Assert.All(foregrounds, attribute => Assert.Equal(Normalize(PrimaryBrush), Normalize(attribute.Value)));

        AssertRemarkAutomationId(panel);
        string[] bindings = ["Remark", "Commentary", "DisplayedFinalSummary", "Timing", "Step", "Title", "Status", "Detail"];
        var textValues = panel.Descendants().Attributes()
            .Where(attribute => attribute.Name.LocalName is "Text" or "SpeechText.Text" or "Value")
            .Select(attribute => Normalize(attribute.Value));
        Assert.All(bindings, binding => Assert.Contains(Normalize($"{{Binding {binding}}}"), textValues));
    }

    [Fact]
    public void Progress_bar_state_colors_remain_literal()
    {
        var panel = Load(ProgressFile);
        var bar = Assert.Single(panel.Descendants(Wpf + "ProgressBar"));
        string[] colors = ["#9fb0c0", "#5ee07a", "#ff8c1a", "#ff4d4d"];
        var setters = bar.Descendants(Wpf + "Setter").Where(setter => Value(setter, "Property") == "Foreground");
        Assert.Equal(colors.Select(Normalize), setters.Select(setter => Value(setter, "Value")));
        Assert.All(colors, color => Assert.Single(panel.DescendantsAndSelf().Attributes(),
            attribute => Normalize(attribute.Value).Contains(Normalize(color), StringComparison.Ordinal)));
    }

    [Fact]
    public void Warning_and_progress_labels_bindings_and_chrome_are_unchanged()
    {
        var window = Load(WarningFile);
        AssertAttribute(window, "Title", "Virgil 2.0 — Avertissement bêta");
        AssertAttribute(window, "Width", "540");

        var ok = Assert.Single(window.Descendants(Wpf + "Button"));
        AssertAttribute(ok, "Content", "OK");
        AssertAttribute(ok, "Style", "{StaticResource VirgilPrimaryButton}");
        AssertAttribute(ok, "Click", "Accept_Click");

        var panel = Load(ProgressFile);
        string[] labels = ["Fermer le bilan", "Annuler"];
        var buttons = panel.Descendants(Wpf + "Button").ToArray();
        Assert.Equal(labels.Select(Normalize), buttons.Select(button => Value(button, "Content")));
        Assert.All(buttons, button => Assert.Null(button.Attribute("Style")));
        AssertRemarkAutomationId(panel);
        Assert.DoesNotContain(panel.DescendantsAndSelf(), element => element.Name.LocalName == "VirgilCoreControl");
    }

    private static void AssertRemarkAutomationId(XElement panel) =>
        Assert.Single(panel.Descendants(Wpf + "TextBlock"),
            block => Value(block, "AutomationProperties.AutomationId") == "VirgilRemarkText");

    private static void AssertAttribute(XElement element, string name, string expected) =>
        Assert.Equal(Normalize(expected), Value(element, name));

    private static string? Value(XElement element, string name) =>
        element.Attribute(name) is { } attribute ? Normalize(attribute.Value) : null;

    private static string Normalize(string value) => value.ReplaceLineEndings("\n");

    private static XElement Load(string file)
    {
        var path = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", file);
        return XElement.Parse(Normalize(File.ReadAllText(path)));
    }
}
