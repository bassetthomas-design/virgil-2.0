using System.Diagnostics;
using System.IO;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC26NettoyageAppTests
{
    [Fact]
    public void T8_GroupsRemainingFilesAndPreservesSelection()
    {
        var preview = Preview(1200);
        var review = ReviewFor(preview);
        var zone = Assert.Single(Assert.Single(review.Categories).Children);
        var folder = ExpandFolder(zone);
        Assert.Equal(501, folder.Children.Count);
        Assert.Equal(preview.Candidates.Take(500).Select(p => Path.GetFileName(p.FullPath)),
            folder.Children.Take(500).Select(node => node.Title));

        var group = folder.Children[500];
        Assert.Equal("… et 700 autres fichiers", group.Title);
        Assert.Equal(700, group.FileCount);
        Assert.Equal(700 * 64L, group.Bytes);
        Assert.True(group.CanCheck);
        Assert.Empty(group.Children);
        group.IsChecked = false;
        var reduced = Assert.Single(review.BuildSelection());
        Assert.Equal(500, reduced.Candidates.Count);
        Assert.Equal(500, reduced.EligibleFileCount);
        Assert.Null(folder.IsChecked);
        group.IsChecked = true;
        Assert.Equal(1200, Assert.Single(review.BuildSelection()).Candidates.Count);
    }

    [Fact]
    public void T9_ExpandsAndTogglesOneHundredThousandFilesUnderTenSeconds()
    {
        var preview = Preview(100_000);
        var timer = Stopwatch.StartNew();
        var review = ReviewFor(preview);
        var zone = Assert.Single(Assert.Single(review.Categories).Children);
        var folder = ExpandFolder(zone);
        zone.IsChecked = false;
        Assert.False(review.HasSelection);
        zone.IsChecked = true;
        Assert.True(review.HasSelection);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), $"Revue : {timer.Elapsed}");
        Assert.Equal(501, folder.Children.Count);
        Assert.Equal(99_500, folder.Children[500].FileCount);
    }

    [Fact]
    public async Task T10_ShowsOnlyTwentyTargetPaths()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var preview = Preview(25);
        fixture.Previews.Items = [preview];
        await fixture.Analyze();
        Assert.Single(fixture.Vm.Groups.SelectMany(group => group.Rows)).IsSelected = true;
        var pending = fixture.Run();
        try
        {
            var lines = fixture.Vm.ValidationRoot.Split('\n');
            Assert.Equal(21, lines.Length);
            Assert.Equal(CleanupSelectionAction.CreatePreview([preview]).Targets.Take(20), lines.Take(20));
            Assert.Equal("… et 5 autres cibles", lines[20]);
        }
        finally
        {
            fixture.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }
    }

    [Fact]
    public async Task T11_ReevaluatesCriticalRiskWhenReviewSelectionChanges()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var normal = Preview(1);
        var browser = Preview(1, CleanupZoneId.BrowserBraveCache);
        var personal = browser with { Candidates = [browser.Candidates[0] with { IsPersonalFolder = true }] };
        fixture.Previews.Items = [normal, personal];
        await fixture.Analyze();
        foreach (var row in fixture.Vm.Groups.SelectMany(group => group.Rows)) row.IsSelected = true;
        var pending = fixture.Run();
        try
        {
            Assert.True(fixture.Vm.RequiresCriticalConfirmation);
            var zone = Assert.Single(fixture.Vm.Review!.Categories.SelectMany(category => category.Children),
                node => node.Title == personal.Definition.DisplayName);
            zone.IsChecked = false;
            Assert.False(fixture.Vm.RequiresCriticalConfirmation);
            Assert.Empty(fixture.Vm.CriticalConfirmationNotice);
            zone.IsChecked = true;
            Assert.True(fixture.Vm.RequiresCriticalConfirmation);
        }
        finally
        {
            fixture.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }
    }

    private static CleanupReviewViewModel ReviewFor(CleanupZonePreview preview) =>
        new([new CleanupCategoryItem("Nettoyage", [new CleanupSelectionRow(preview) { IsSelected = true }])]);

    private static CleanupReviewNode ExpandFolder(CleanupReviewNode zone)
    {
        zone.IsExpanded = true;
        var folder = Assert.Single(zone.Children);
        folder.IsExpanded = true;
        return folder;
    }

    private static CleanupZonePreview Preview(int count, CleanupZoneId id = CleanupZoneId.UserTemporaryFiles)
    {
        const string root = @"C:\T";
        var definition = new CleanupZoneDefinition(id, id.ToString(), "Description", root, TimeSpan.Zero,
            CleanupRiskLevel.Low, "Attention", "Effet", "Non touché", 1);
        var now = DateTimeOffset.Now;
        var candidates = Enumerable.Range(0, count).Select(i =>
            new CleanupCandidate(id, $@"C:\T\{id}-f{i}.tmp", $"{id}-f{i}.tmp", 64, now.AddDays(-3), true, null)).ToArray();
        return new(definition, now, count, count, 64L * count, 0, candidates, []);
    }
}
