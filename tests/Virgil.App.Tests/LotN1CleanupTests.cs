using System.Xml.Linq;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotN1CleanupTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string VisibilityConverter = ", Converter={StaticResource BooleanToVisibilityConverter}}";

    [Fact]
    public async Task Categories_group_the_previous_labels_and_show_bytes_and_row_counts()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var expected = new Dictionary<string, CleanupZoneId[]>
        {
            ["Temporaires et caches"] = [CleanupZoneId.UserTemporaryFiles, CleanupZoneId.BrowserChromeCache,
                CleanupZoneId.BattleNetCache, CleanupZoneId.InternetCache],
            ["Restes de logiciels désinstallés"] = [CleanupZoneId.SoftwareLeftovers],
            ["Corbeille"] = [CleanupZoneId.RecycleBin],
            ["Informations et à vérifier"] = [CleanupZoneId.OldDownloads, CleanupZoneId.WindowsOld, CleanupZoneId.PrefetchInformation],
            ["Nettoyage de Windows"] = [CleanupZoneId.WindowsUpdateCache, CleanupZoneId.DeliveryOptimizationCache, CleanupZoneId.WindowsComponentStore]
        };
        fixture.Previews.Items = expected.Values.SelectMany(ids => ids).Select((id, index) =>
            new CleanupZonePreview(new CleanupZoneDefinition(id, id.ToString(), "Description", "Zone test",
                TimeSpan.FromDays(2), CleanupRiskLevel.Low, "Attention", "Effet", "Non touché", index),
                DateTimeOffset.UtcNow, 2, 2, 1024L * (index + 1), 0, [], [])).ToArray();

        await fixture.Analyze();

        Assert.Equal(expected.Keys.Order(), fixture.Vm.Categories.Select(category => category.Title).Order());
        foreach (var category in fixture.Vm.Categories)
        {
            Assert.Equal(expected[category.Title].Order(), category.Rows.Select(row => row.Preview.Definition.Id).Order());
            var bytes = category.Rows.Sum(row => row.Preview.EligibleBytes);
            Assert.Equal($"{category.Title} — {ScanRules.FormatBytes(bytes)} ({category.Rows.Count})", category.Header);
        }
    }

    [Fact]
    public void Main_buttons_use_complementary_visibility_and_keep_the_existing_controls()
    {
        var (_, view) = ReadView();
        var controls = view.Descendants().Where(element => element.Attribute(Xaml + "Name") is not null)
            .ToDictionary(element => (string)element.Attribute(Xaml + "Name")!);
        var primary = view.Descendants(Wpf + "Button").Where(button =>
            (string?)button.Attribute("Style") == "{StaticResource VirgilPrimaryButton}" &&
            !button.Ancestors().Any(parent => (string?)parent.Attribute(Xaml + "Name") is
                "CleanupReportOverlay")).ToArray();

        foreach (var name in new[] { "AnalyzeZonesButton", "AnalyzeAgainButton", "LaunchCleanupButton", "AdvancedCleanupButton",
                     "ReviewManualButton", "ViewCleanupReportButton", "ZonesPanel" })
            Assert.True(controls.ContainsKey(name), name);

        Assert.Contains(view.Descendants(Wpf + "Button"), button =>
            (string?)button.Attribute("Command") == "{Binding SelectAllCommand}");
        Assert.Contains(controls["AnalyzeZonesButton"], primary);
        Assert.Contains(controls["LaunchCleanupButton"], primary);
        Assert.DoesNotContain(primary, button => button != controls["AnalyzeZonesButton"] &&
            button != controls["LaunchCleanupButton"] && (string?)button.Attribute("Visibility") != "Collapsed");
        Assert.Equal("Collapsed", (string?)controls["AdvancedCleanupButton"].Attribute("Visibility"));
        Assert.Equal("{Binding IsAnalyzeVisible" + VisibilityConverter,
            (string?)controls["AnalyzeZonesButton"].Attribute("Visibility"));
        Assert.Equal("{Binding HasCompletedAnalysis" + VisibilityConverter,
            (string?)controls["LaunchCleanupButton"].Attribute("Visibility"));
        Assert.DoesNotContain(controls["AnalyzeAgainButton"], primary);
        Assert.Equal("{StaticResource VirgilSecondaryButton}", (string?)controls["AnalyzeAgainButton"].Attribute("Style"));
        Assert.Equal("{Binding HasCompletedAnalysis" + VisibilityConverter,
            (string?)controls["AnalyzeAgainButton"].Attribute("Visibility"));
    }

    [Fact]
    public void View_has_no_global_cleanup_and_details_start_closed()
    {
        var (source, view) = ReadView();
        var root = TestRepositoryRoot.FindRepositoryRoot();
        var model = File.ReadAllText(Path.Combine(root, "src", "Virgil.App", "ViewModels", "CleanupViewModel.cs"))
            .ReplaceLineEndings("\n");
        Assert.DoesNotContain("TOUT NETTOYER", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TOUT NETTOYER", model, StringComparison.OrdinalIgnoreCase);

        var expanders = view.Descendants(Wpf + "Expander").ToArray();
        foreach (var header in new[] { "{Binding Header}", "Quarantaine" })
            Assert.Single(expanders, expander => (string?)expander.Attribute("Header") == header);
        var review = XDocument.Load(Path.Combine(root, "src", "Virgil.App", "Views", "CleanupReviewWindow.xaml"));
        var technical = Assert.Single(review.Descendants(Wpf + "Expander"), expander => (string?)expander.Attribute("Header") == "Détails techniques");
        Assert.Equal("False", (string?)technical.Attribute("IsExpanded"));
        Assert.All(expanders, expander =>
        {
            Assert.True((string?)expander.Attribute("IsExpanded") is null or "False");
            Assert.DoesNotContain(expander.Element(Wpf + "Expander.Style")?.Elements(Wpf + "Style")
                    .SelectMany(style => style.Elements(Wpf + "Setter")) ?? [],
                setter => (string?)setter.Attribute("Property") == "IsExpanded" &&
                    (string?)setter.Attribute("Value") != "False");
        });
    }

    [Fact]
    public void Main_view_has_no_duplicate_information_tabs()
    {
        var (_, view) = ReadView();
        Assert.DoesNotContain(view.Descendants(Wpf + "TabControl"), tabs =>
            (string?)tabs.Attribute("ItemsSource") == "{Binding AdditionalSections}");
        Assert.Contains(view.Descendants(Wpf + "TextBlock"), block =>
            (string?)block.Attribute("Text") == "{Binding SafetySummary}");
    }

    private static (string Source, XDocument View) ReadView()
    {
        var source = File.ReadAllText(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
            "src", "Virgil.App", "Views", "CleanupView.xaml")).ReplaceLineEndings("\n");
        return (source, XDocument.Parse(source));
    }
}
