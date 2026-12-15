using System.Xml.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using Virgil.App.Views;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Virgil.Contracts;
using Virgil.App.ViewModels;
using Xunit;

namespace Virgil.Tests;

// ShowDialog pumps a nested frame on the shared STA. Keep unrelated WPF
// tests out of that frame while the cleanup dialog owns the dispatcher.
[CollectionDefinition("Confirmation modale Nettoyage", DisableParallelization = true)]
public sealed class CleanupModalTestCollection { }

[Collection("Confirmation modale Nettoyage")]
public sealed class LotN3CleanupTests
{
    [Fact]
    public async Task Selectable_unchecked_row_disables_execution_until_checked()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        fixture.Previews.Items = [Preview(CleanupZoneId.SoftwareLeftovers)];
        await fixture.Analyze();
        var row = Assert.Single(Assert.Single(fixture.Vm.Categories).Rows);
        Assert.True(row.CanSelect);
        Assert.False(row.IsSelected);
        Assert.False(fixture.Vm.IsLaunchCleanupEnabled);
        Assert.False(fixture.Vm.IsAdvancedCleanupEnabled);
        await fixture.Run();
        Assert.Contains("Rien n'est coché.\nCochez au moins un élément à nettoyer.",
            fixture.Messages.Select(message => message.ReplaceLineEndings("\n")));
        row.IsSelected = true;
        Assert.True(fixture.Vm.IsLaunchCleanupEnabled);
        row.IsSelected = false;
        Assert.False(fixture.Vm.IsLaunchCleanupEnabled);
    }

    [Fact]
    public async Task Report_explains_every_refusal_and_limits_the_journal_to_200_lines()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var preview = Preview(CleanupZoneId.UserTemporaryFiles, 202);
        fixture.Previews.Items = [preview];
        fixture.Actions.Handler = (zone, _) => Task.FromResult(WithItems(
            new(zone.Definition, CleanupStepStatus.Completed, 0, 0, 202, 0, TimeSpan.Zero, []),
            zone.Candidates.Select(candidate => (candidate.FullPath, "Skipped", (string?)"Fichier devenu récent.", (string?)null, 0L))));
        await RunConfirmed(fixture);
        var report = fixture.Vm.ReportText.ReplaceLineEndings("\n");
        Assert.Contains("terminée — aucun fichier supprimé", report);
        Assert.Contains("Motifs des fichiers ignorés ou en échec", report);
        Assert.Contains("Fichier devenu récent.", report);
        var journal = report.Split("Journal par élément\n", StringSplitOptions.None)[1];
        Assert.Equal(200, journal.Split('\n').Count(line => line.Contains(" — ignoré", StringComparison.Ordinal)));
        Assert.Contains("… 2 autres éléments", journal);
        Assert.Contains("Nettoyage terminé : aucun fichier supprimé.\n202 ignorés, 0 en échec : voir le rapport.",
            fixture.Messages.Select(message => message.ReplaceLineEndings("\n")));
    }

    [Fact]
    public async Task Refresh_removes_deleted_files_and_preserves_failed_candidates_and_scan_date()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var preview = Preview(CleanupZoneId.UserTemporaryFiles, 2);
        fixture.Previews.Items = [preview];
        fixture.Actions.Handler = (zone, _) => Task.FromResult(WithItems(
            new(zone.Definition, CleanupStepStatus.PartialFailure, 1, 4, 0, 1, TimeSpan.Zero, []),
            [(zone.Candidates[0].FullPath, "Deleted", null, null, 4L),
             (zone.Candidates[1].FullPath, "Failed", "Lecture seule.", "UnauthorizedAccessException (0x80070005)", 0L)]));
        await RunConfirmed(fixture);
        var category = Assert.Single(fixture.Vm.Categories);
        var remaining = Assert.Single(category.Rows).Preview;
        var candidate = Assert.Single(remaining.Candidates);
        Assert.Equal(preview.Candidates[1].FullPath, candidate.FullPath);
        Assert.Equal("Lecture seule.", candidate.ExclusionReason);
        Assert.True(candidate.IsEligible);
        Assert.Equal(4, remaining.EligibleBytes);
        Assert.Equal(preview.GeneratedAt, remaining.GeneratedAt);
        Assert.False(fixture.Vm.HasCompletedAnalysis);
    }

    [Fact]
    public void Compact_view_uses_one_scroll_and_modal_defaults_to_cancel()
    {
        var folder = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", "Views");
        var page = XDocument.Load(Path.Combine(folder, "CleanupView.xaml"));
        var dialog = XDocument.Load(Path.Combine(folder, "CleanupReviewWindow.xaml"));
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        const string automationId = "AutomationProperties.AutomationId";
        var scroll = Assert.Single(page.Descendants(wpf + "ScrollViewer"), node => (string?)node.Attribute(automationId) == "CleanupPageScroll");
        Assert.DoesNotContain(page.Descendants().Attributes(xaml + "Name"),
            name => name.Value == "ZoneValidationOverlay" || name.Value.StartsWith("Validation", StringComparison.Ordinal));
        Assert.All(scroll.Descendants(wpf + "ListBox"),
            list => Assert.Equal("Disabled", (string?)list.Attribute("ScrollViewer.VerticalScrollBarVisibility")));
        Assert.Empty(scroll.Descendants().Attributes("MaxHeight"));
        Assert.Single(dialog.Descendants(wpf + "TreeView"), node => (string?)node.Attribute(automationId) == "CleanupReviewTree");
        var no = Assert.Single(dialog.Descendants(wpf + "Button"), node => (string?)node.Attribute(automationId) == "CleanupReviewNoButton");
        var yes = Assert.Single(dialog.Descendants(wpf + "Button"), node => (string?)node.Attribute(automationId) == "CleanupReviewYesButton");
        Assert.Equal("True", (string?)no.Attribute("IsDefault"));
        Assert.Equal("True", (string?)no.Attribute("IsCancel"));
        Assert.Null(yes.Attribute("IsDefault"));
    }

    [Fact]
    public void Review_materializes_folders_and_files_only_on_expansion_and_preserves_cascade_state()
    {
        var preview = Preview(CleanupZoneId.SoftwareLeftovers, 5000);
        preview = preview with { Candidates = preview.Candidates.Append(
            new CleanupCandidate(preview.Definition.Id, Path.Combine(preview.Definition.RootPath, "photo.png"),
                "photo.png", 9, preview.GeneratedAt, false, "Extension protégée.")).ToArray() };
        var category = new CleanupCategoryItem("Restes", [new CleanupSelectionRow(preview) { IsSelected = true }]);
        var type = typeof(CleanupViewModel).Assembly.GetType("Virgil.App.ViewModels.CleanupReviewViewModel");
        Assert.NotNull(type);
        var review = Activator.CreateInstance(type, (object)new[] { category })!;
        var root = Assert.Single(Nodes(review, "Categories"));
        var zone = Assert.Single(Nodes(root, "Children"));
        Assert.Null(Read(Assert.Single(Nodes(zone, "Children")), "Title"));
        Set(root, "IsChecked", false);
        Assert.Equal(false, Read(review, "HasSelection"));
        Set(root, "IsChecked", true);
        Assert.Equal(true, Read(zone, "IsChecked"));
        Assert.Equal(20009L, Read(zone, "Bytes"));
        Set(zone, "IsExpanded", true);
        var folder = Assert.Single(Nodes(zone, "Children"));
        Assert.Null(Read(Assert.Single(Nodes(folder, "Children")), "Title"));
        Set(folder, "IsExpanded", true);
        var files = Nodes(folder, "Children");
        Assert.Equal(501, files.Length);
        var group = files[^1];
        Assert.Equal("… et 4501 autres fichiers", Read(group, "Title"));
        Set(group, "IsChecked", false);
        Set(group, "IsChecked", true);
        var selection = Assert.IsAssignableFrom<IReadOnlyList<CleanupZonePreview>>(
            type.GetMethod("BuildSelection")!.Invoke(review, null));
        Assert.DoesNotContain(CleanupSelectionAction.CreatePreview(selection).Targets,
            path => Path.GetFileName(path) == "photo.png");
        Set(files[0], "IsChecked", false);
        Assert.Null(Read(root, "IsChecked"));
        var reduced = Assert.Single(Assert.IsAssignableFrom<IEnumerable<CleanupZonePreview>>(
            type.GetMethod("BuildSelection")!.Invoke(review, null)));
        Assert.Equal(4999, reduced.EligibleFileCount);
        Assert.Equal(19996L, reduced.EligibleBytes);
        Assert.All(reduced.Candidates, candidate => Assert.True(candidate.IsEligible));
    }

    [Fact]
    public async Task Excluding_a_file_rebuilds_the_action_and_original_confirmation_is_refused()
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var preview = Preview(CleanupZoneId.UserTemporaryFiles, 2);
        fixture.Previews.Items = [preview];
        var disk = preview.Candidates.Select(candidate => candidate.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        fixture.Actions.Handler = (zone, _) =>
        {
            foreach (var candidate in zone.Candidates) disk.Remove(candidate.FullPath);
            return Task.FromResult(new CleanupStepResult(zone.Definition, CleanupStepStatus.Completed, 1, 4, 0, 0, TimeSpan.Zero, []));
        };
        await fixture.Analyze();
        var command = fixture.Run();
        try
        {
            var review = Assert.IsType<CleanupReviewViewModel>(fixture.Vm.Review);
            var original = CleanupSelectionAction.CreatePreview(review.BuildSelection());
            var zone = Assert.Single(Assert.Single(review.Categories).Children);
            zone.IsExpanded = true;
            var folder = Assert.Single(zone.Children);
            folder.IsExpanded = true;
            folder.Children[0].IsChecked = false;
            var reduced = CleanupSelectionAction.CreatePreview(review.BuildSelection());
            var authority = new ConfirmationService(TimeProvider.System);
            var plan = authority.Issue(original, new(RiskConfirmationPolicy.RequiredLevel(original.RiskLevel), null));
            Assert.False(authority.TryConsume(plan, reduced).IsAccepted);
            Assert.True(fixture.Vm.CanAcceptReview);
            folder.IsChecked = false;
            Assert.False(fixture.Vm.CanAcceptReview);
            folder.Children[1].IsChecked = true;
            fixture.Vm.ExecuteDecisionCommand.Execute(null);
        }
        finally
        {
            if (fixture.Vm.IsValidationOpen) fixture.Vm.CancelDecisionCommand.Execute(null);
            await command;
        }
        Assert.Equal(preview.Candidates[0].FullPath, Assert.Single(disk));
    }

    [Theory, Trait("Category", "Windows")]
    [InlineData("non")]
    [InlineData("escape")]
    [InlineData("oui")]
    [InlineData("viewmodel")]
    public Task Modal_routes_decisions_and_defaults_to_no(string decision) =>
        ThemeContrastTests.OnStaWithin(TimeSpan.FromSeconds(15), async deadline =>
        {
            var fixture = new CleanupViewModelTests.Fixture();
            fixture.Previews.Items = [Preview(CleanupZoneId.UserTemporaryFiles)];
            await fixture.Analyze();
            var owner = new Window { Content = new CleanupView(fixture.Vm), Width = 900, Height = 700 };
            owner.Show();
            var pending = fixture.Run();
            try
            {
                CleanupReviewWindow? modal = null;
                await WpfConditionWait.UntilAsync(() =>
                {
                    modal = owner.OwnedWindows.OfType<CleanupReviewWindow>().SingleOrDefault(window => window.IsVisible);
                    return modal is not null;
                }, "fenêtre de confirmation visible", () => fixture.Vm.StatusText, deadline);
                Assert.NotNull(modal);
                Assert.True(fixture.Vm.IsValidationOpen);
                var no = Assert.IsType<Button>(modal.FindName("CleanupReviewNoButton"));
                Assert.True(no.IsDefault);
                Assert.True(no.IsCancel);
                Assert.Same(no, System.Windows.Input.FocusManager.GetFocusedElement(modal));

                if (decision == "viewmodel")
                    Assert.True(fixture.Vm.TryCloseOverlay());
                else if (decision == "escape")
                {
                    var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(modal), Environment.TickCount, Key.Escape)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent
                    };
                    no.RaiseEvent(escape);
                }
                else
                {
                    var button = decision == "non" ? no : Assert.IsType<Button>(modal.FindName("CleanupReviewYesButton"));
                    var peer = new ButtonAutomationPeer(button);
                    Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
                }

                await WpfConditionWait.CompletionAsync(pending, "décision de confirmation", deadline);
                await WpfConditionWait.UntilAsync(() => !modal.IsVisible, "fenêtre fermée", () => fixture.Vm.StatusText, deadline);
                Assert.Equal(decision == "oui" ? 1 : 0, fixture.Confirmation.Calls);
                Assert.Equal(decision == "oui", fixture.Actions.Order.Any(item => item.StartsWith("Execute:", StringComparison.Ordinal)));
            }
            finally
            {
                if (fixture.Vm.IsValidationOpen) fixture.Vm.CancelDecisionCommand.Execute(null);
                owner.Close();
                await pending;
            }
        });

    private static object? Read(object source, string name) =>
        source.GetType().GetProperty(name)!.GetValue(source);

    private static void Set(object source, string name, object value) =>
        source.GetType().GetProperty(name)!.SetValue(source, value);

    private static object[] Nodes(object source, string name) =>
        Assert.IsAssignableFrom<System.Collections.IEnumerable>(Read(source, name)).Cast<object>().ToArray();

    private static async Task RunConfirmed(CleanupViewModelTests.Fixture fixture)
    {
        await fixture.Analyze();
        fixture.Vm.SelectAllCommand.Execute(null);
        var run = fixture.Run();
        try
        {
            Assert.True(fixture.Vm.IsValidationOpen);
            fixture.Vm.ExecuteDecisionCommand.Execute(null);
        }
        finally
        {
            if (fixture.Vm.IsValidationOpen) fixture.Vm.CancelDecisionCommand.Execute(null);
            await run;
        }
    }

    private static CleanupZonePreview Preview(CleanupZoneId id, int count = 1)
    {
        var root = Path.GetFullPath("virgil-n3-fixture");
        var now = DateTimeOffset.UtcNow;
        var zone = new CleanupZoneDefinition(id, "Zone N3", "", root, TimeSpan.Zero, CleanupRiskLevel.Low, "", "", "", 0)
        {
            Classification = id == CleanupZoneId.SoftwareLeftovers ? CleanupClassification.AdvancedCleanable : CleanupClassification.Cleanable
        };
        return new(zone, now, count, count, 4L * count, 0, Enumerable.Range(1, count).Select(i =>
            new CleanupCandidate(id, Path.Combine(root, $"f{i}.tmp"), $"f{i}.tmp", 4, now, true, null)).ToArray(), []);
    }

    private static CleanupStepResult WithItems(CleanupStepResult step,
        IEnumerable<(string Path, string Result, string? Reason, string? Code, long Bytes)> values)
    {
        var property = typeof(CleanupStepResult).GetProperty("Items");
        Assert.NotNull(property);
        var itemType = property.PropertyType.GetGenericArguments()[0];
        var resultType = itemType.Assembly.GetType("Virgil.Contracts.CleanupItemResult", throwOnError: true)!;
        var items = values.ToArray();
        var array = Array.CreateInstance(itemType, items.Length);
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            array.SetValue(Activator.CreateInstance(itemType, item.Path, Enum.Parse(resultType, item.Result),
                item.Reason, item.Code, item.Bytes), index);
        }
        property.SetValue(step, array);
        return step;
    }
}
