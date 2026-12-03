using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

[Trait("Category", "Windows")]
public sealed class LotNettoyageInfosTests
{
    private const string EmptySelection = "Sélection : 0 zone(s) · 0 fichiers · 0 o";
    private const string DefaultSelection = "Sélection : 1 zone(s) · 2 fichiers · 2 Ko";
    private const string FullSelection =
        "Sélection : 3 zone(s) · 7 fichiers · 5 Ko · Corbeille incluse (suppression définitive)";

    [Fact]
    public Task Rendered_selection_summary_follows_every_check() => ThemeContrastTests.OnSta(async () =>
    {
        var fixture = CreateFixture();
        var view = new CleanupView(fixture.Vm);
        var window = Show(view);
        try
        {
            await Settle(window);
            var beforeAnalysis = VisibleTexts(view);
            var analyze = Assert.IsType<Button>(view.FindName("AnalyzeZonesButton"));
            var launch = Assert.IsType<Button>(view.FindName("LaunchCleanupButton"));
            Assert.True(analyze.IsVisible);
            Assert.False(launch.IsVisible);

            await fixture.Analyze().WaitAsync(TimeSpan.FromSeconds(10));
            await Settle(window);
            Assert.False(analyze.IsVisible);
            Assert.True(launch.IsVisible);
            Assert.True(Assert.IsType<Button>(view.FindName("AnalyzeAgainButton")).IsVisible);
            Assert.Contains(DefaultSelection, VisibleTexts(view));
            Assert.Contains(EmptySelection, beforeAnalysis);

            fixture.Vm.SelectAllCommand.Execute(null);
            await Settle(window);
            Assert.Contains(FullSelection, VisibleTexts(view));

            var category = Assert.Single(Descendants<Expander>(view), e => e.DataContext is CleanupCategoryItem item &&
                item.Rows.Any(row => row.Preview.Definition.Id == CleanupZoneId.RecycleBin));
            category.IsExpanded = true;
            await Settle(window);
            var recycle = Assert.Single(Descendants<CheckBox>(category), c => c.DataContext is CleanupSelectionRow row &&
                row.Preview.Definition.Id == CleanupZoneId.RecycleBin);
            recycle.IsChecked = false;
            await Settle(window);
            Assert.Contains("Sélection : 2 zone(s) · 4 fichiers · 4 Ko", VisibleTexts(view));
            recycle.IsChecked = true;
            await Settle(window);
            Assert.Contains(FullSelection, VisibleTexts(view));

            fixture.Vm.DeselectAllCommand.Execute(null);
            await Settle(window);
            Assert.Contains(EmptySelection, VisibleTexts(view));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Rendered_safety_totals_are_visible_without_additional_information_tabs() =>
        ThemeContrastTests.OnSta(async () =>
    {
        var fixture = CreateFixture();
        await fixture.Analyze().WaitAsync(TimeSpan.FromSeconds(10));
        var view = new CleanupView(fixture.Vm);
        var window = Show(view);
        try
        {
            await Settle(window);
            Assert.Empty(Descendants<TabControl>(view));
            Assert.Contains("Sans risque : 2 Ko · À vérifier : 3 Ko", VisibleTexts(view));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public async Task Entries_are_unchanged_by_sections()
    {
        var fixture = CreateFixture();
        await fixture.Analyze().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new[]
        {
            "CleanupSectionTitleItem",
            "CleanupZoneItemViewModel",
            "CleanupSectionTitleItem",
            "CleanupZoneItemViewModel",
            "CleanupZoneItemViewModel",
            "CleanupZoneItemViewModel",
            "CleanupTextCardItem",
            "CleanupTextCardItem",
            "CleanupTextCardItem"
        }, fixture.Vm.Entries.Select(entry => entry.GetType().Name).ToArray());
    }

    private static CleanupViewModelTests.Fixture CreateFixture()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var safe = new CleanupZonePreview(
            new CleanupZoneDefinition(CleanupZoneId.UserTemporaryFiles, "Temp", "Description", "Zone test",
                TimeSpan.FromDays(2), CleanupRiskLevel.Low, "Attention", "Effet", "Non touché", 0)
            {
                Classification = CleanupClassification.Cleanable
            }, DateTimeOffset.Now, 3, 2, 2048, 1, [], []);
        var advanced = safe with
        {
            Definition = safe.Definition with
            {
                Id = CleanupZoneId.BrowserChromeCache,
                Classification = CleanupClassification.AdvancedCleanable,
                DisplayOrder = 1
            }
        };
        var recycleDefinition = Assert.Single(CleanupZoneCatalog.CreateDefault(), z => z.Id == CleanupZoneId.RecycleBin);
        var recycle = new PersonalFolderPolicy(new EmptyCleanupSource()).Apply(
            new CleanupZonePreview(recycleDefinition, DateTimeOffset.UtcNow, 3, 3, 1024, 0, [], []));
        var information = safe with
        {
            Definition = safe.Definition with
            {
                Id = CleanupZoneId.PrefetchInformation,
                Classification = CleanupClassification.InformationOnly,
                IsExecutable = false,
                DisplayOrder = 2
            },
            EligibleFileCount = 0,
            EligibleBytes = 0
        };
        fixture.Previews.Items = [safe, advanced, recycle, information];
        return fixture;
    }

    private static Window Show(FrameworkElement view)
    {
        var window = new Window
        {
            Content = view, Width = 1600, Height = 900, ShowInTaskbar = false,
            Background = Brushes.White, Foreground = Brushes.Black
        };
        window.Show();
        return window;
    }

    private static async Task Settle(Window window)
    {
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static string[] VisibleTexts(DependencyObject root) =>
        Descendants<TextBlock>(root).Where(block => block.IsVisible).Select(block => block.Text).ToArray();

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
