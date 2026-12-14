using System.IO;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Virgil.Core.Reports;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC22NettoyageSystemeAppTests
{
    private const CleanupZoneId Components = CleanupZoneId.WindowsComponentStore;
    private const CleanupZoneId Temporary = CleanupZoneId.UserTemporaryFiles;

    [Fact]
    public void T18_ZeroByteSystemRowsAreVisibleWhenEligible()
    {
        var group = new CleanupGroupItem(CleanupGroup.AVerifier,
            new[] { Preview(Components, 1), Preview(CleanupZoneId.WindowsUpdateCache, 0), Preview(CleanupZoneId.RecycleBin, 0), Preview(Temporary, 0) });
        Assert.Equal(new[] { Components, CleanupZoneId.WindowsUpdateCache, CleanupZoneId.RecycleBin }, group.Rows.Select(row => row.Preview.Definition.Id));
    }

    [Fact]
    public void T19_ReviewRetainsSystemZoneUntilExplicitlyDeselected()
    {
        var temporary = Preview(Temporary, 2);
        var candidates = new[] { "a.tmp", "b.tmp" }.Select(name => new CleanupCandidate(
            Temporary, Path.Combine(temporary.Definition.RootPath, name), name, 5, DateTimeOffset.UtcNow, true, null)).ToArray();
        temporary = temporary with { Candidates = candidates, EligibleBytes = 10 };
        var components = Preview(Components, 1);
        var rows = new[] { new CleanupSelectionRow(temporary) { IsSelected = true }, new CleanupSelectionRow(components) { IsSelected = true } };
        var model = new CleanupReviewViewModel([new CleanupCategoryItem("Nettoyage", rows)]);
        Assert.True(model.HasSelection);
        Assert.Equal(new[] { temporary, components }, model.BuildSelection());
        var zones = Assert.Single(model.Categories).Children;
        zones[0].IsExpanded = true;
        var folder = Assert.Single(zones[0].Children);
        folder.IsExpanded = true;
        folder.Children[0].IsChecked = false;
        Assert.Contains(components, model.BuildSelection());
        Assert.Single(model.BuildSelection()[0].Candidates);
        zones[1].IsExpanded = true;
        Assert.Single(zones[1].Children).IsChecked = false;
        Assert.DoesNotContain(components, model.BuildSelection());
    }

    [Fact]
    public void T20_ConfirmationTargetsAndReportsShowMeasuredSpace()
    {
        var components = Preview(Components, 1);
        Assert.Equal(new[] { components.Definition.RootPath }, CleanupActionPreviewFactory.Create(components).Targets);
        const string summary = "Espace libéré : 5 Ko (espace libre avant : 10 Ko, après : 15 Ko).";
        var step = new CleanupStepResult(Preview(CleanupZoneId.WindowsUpdateCache, 1).Definition,
            CleanupStepStatus.Completed, 0, 5000, 0, 0, TimeSpan.Zero, []) { SpaceSummary = summary };
        var result = new CleanupSelectionActionResult(new CleanupSelectionResult([step], null));
        Assert.Equal(summary, Assert.Single(result.Effects));
        var report = new CleanupSessionReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, TimeSpan.Zero, [step], []);
        Assert.Equal(summary, Assert.Single(ReportMapper.FromCleanup(report, 1).ExecutedActions).Result);
    }

    private static CleanupZonePreview Preview(CleanupZoneId id, int eligible) => new(
        CleanupZoneCatalog.CreateDefault().Single(zone => zone.Id == id), DateTimeOffset.UtcNow, eligible, eligible, 0, 0, [], []);
}
