using System.Xml.Linq;
using Xunit;

namespace Virgil.Tests;

public sealed class ThemeR13Tests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string PageTitle = "{StaticResource VirgilPageTitle}";
    private const string Subtitle = "{StaticResource VirgilSubtitle}";

    private static readonly (string Path, string Title, int CoreCount, string[] Subtitles)[] Views =
    [
        ("Views/ApplicationsView.xaml", "Applications", 2,
            ["DetailsTitleText", "RAPPORT APPLICATIONS", "{Binding ConfirmationTitle}"]),
        ("Views/CleanupView.xaml", "NETTOYAGE COMPLET GUIDÉ V2", 3,
            ["ValidationZoneTitleText", "RAPPORT NETTOYAGE", "{Binding Summary}"]),
        ("Views/InterventionsView.xaml", "Réparation", 2,
            ["ValidationTitleText", "RAPPORT INTERVENTIONS"]),
        ("Views/UpdatesView.xaml", "MISES À JOUR", 2,
            ["ValidationTitleText", "RAPPORT MISES À JOUR"]),
        ("Views/ResourcesView.xaml", "RESSOURCES SYSTÈME", 2,
            ["ValidationTitleText", "RAPPORT RESSOURCES"]),
        ("Views/ReportsHistoryView.xaml", "RAPPORTS / HISTORIQUE", 1,
            ["DetailsTitleText"])
    ];

    [Fact]
    public void Page_titles_use_VirgilPageTitle()
    {
        foreach (var view in Views)
        {
            var title = FindTitle(Load(view.Path), view.Title);
            Assert.Equal(Normalize(PageTitle), Value(title.Attribute("Style")));
            Assert.DoesNotContain(title.Attributes(), attribute =>
                IsFontAttribute(attribute) || attribute.Name.LocalName is "Foreground" or "Background");
        }
    }

    [Fact]
    public void Other_subtitles_in_the_six_views_remain()
    {
        foreach (var view in Views)
        {
            var root = Load(view.Path);
            var title = FindTitle(root, view.Title);
            var subtitles = TextBlocks(root)
                .Where(block => block != title && Value(block.Attribute("Style")) == Normalize(Subtitle))
                .Select(block => Value(block.Attribute(Xaml + "Name") ?? block.Attribute("Text")));
            Assert.Equal(view.Subtitles.Select(Normalize).Order(StringComparer.Ordinal),
                subtitles.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Page_title_texts_and_chrome_are_unchanged()
    {
        foreach (var view in Views)
        {
            var root = Load(view.Path);
            FindTitle(root, view.Title);
            var elements = root.DescendantsAndSelf();
            Assert.Equal(view.CoreCount, elements.Count(element => element.Name.LocalName == "VirgilCoreControl"));
            var attributes = elements.Attributes();
            Assert.DoesNotContain(attributes, IsFontAttribute);
            Assert.DoesNotContain(root.DescendantNodes().OfType<XText>(), node => ContainsRetour(node.Value));

            var retour = attributes.Where(attribute => ContainsRetour(attribute.Value)).ToArray();
            if (view.Path == "Views/UpdatesView.xaml")
            {
                var button = Assert.Single(elements, element =>
                    element.Name.LocalName == "Button" &&
                    Value(element.Attribute(Xaml + "Name")) == Normalize("ReturnHomeButton"));
                Assert.Equal(new[] { button.Attribute("Content"), button.Attribute("AutomationProperties.Name") },
                    retour);
                Assert.Equal(Normalize("RETOUR"), Value(button.Attribute("Content")));
                Assert.Equal(Normalize("Retour accueil"), Value(button.Attribute("AutomationProperties.Name")));
            }
            else
            {
                Assert.Empty(retour);
            }
        }
    }

    private static XElement Load(string path) => XDocument.Load(Path.Combine(
        TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", path)).Root!;

    private static IEnumerable<XElement> TextBlocks(XElement root) =>
        root.Descendants().Where(element => element.Name.LocalName == "TextBlock");

    private static XElement FindTitle(XElement root, string title) =>
        Assert.Single(TextBlocks(root), block => Value(block.Attribute("Text")) == Normalize(title));

    private static bool IsFontAttribute(XAttribute attribute) =>
        attribute.Name.LocalName is "FontSize" or "FontWeight" or "FontStyle" or "FontFamily";

    private static bool ContainsRetour(string value) =>
        Normalize(value).Contains(Normalize("retour"), StringComparison.OrdinalIgnoreCase);

    private static string? Value(XAttribute? attribute) =>
        attribute is null ? null : Normalize(attribute.Value);

    private static string Normalize(string value) => value.ReplaceLineEndings("\n");
}
