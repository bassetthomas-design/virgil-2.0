using System.IO;
using System.Xml.Linq;
using Virgil.Contracts;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC17AppTests
{
    private const string Notice = "Dossier personnel inclus : ces fichiers seront supprimés définitivement. Vérifiez l'arbre puis répondez OUI.";
    private const string Kept = "Dossier du reste conservé : 2 fichier(s) non supprimé(s) — Nom personnel ou sensible détecté.";

    [Fact]
    public async Task Personal_selection_executes_on_yes_with_critical_plan_bound_to_final_preview()
    {
        var fixture = await Prepare();
        var pending = fixture.Run();
        Assert.True(fixture.Vm.RequiresCriticalConfirmation);
        Assert.Equal(Notice, fixture.Vm.CriticalConfirmationNotice);
        var zone = Assert.Single(Assert.Single(fixture.Vm.Review!.Categories).Children);
        zone.IsExpanded = true;
        var folder = Assert.Single(zone.Children);
        folder.IsExpanded = true;
        folder.Children[0].IsChecked = false;
        string? executedPath = null;
        fixture.Actions.Handler = (preview, _) =>
        {
            executedPath = Assert.Single(preview.Candidates).FullPath;
            return Task.FromResult(new CleanupStepResult(preview.Definition, CleanupStepStatus.Completed,
                1, 1, 0, 0, TimeSpan.Zero, []));
        };

        fixture.Vm.ExecuteDecisionCommand.Execute(null);
        await pending;

        Assert.Equal("Execute:UserTemporaryFiles", Assert.Single(fixture.Actions.Order));
        Assert.Equal("second.tmp", Path.GetFileName(executedPath));
        Assert.Equal(1, fixture.Confirmation.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Personal_selection_no_and_escape_execute_nothing(bool escape)
    {
        var fixture = await Prepare();
        var pending = fixture.Run();
        if (escape)
        {
            var views = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", "Views");
            var window = File.ReadAllText(Path.Combine(views, "CleanupReviewWindow.xaml.cs"));
            var owner = File.ReadAllText(Path.Combine(views, "CleanupView.xaml.cs"));
            Assert.Contains("if (e.Key != Key.Escape) return;", window);
            Assert.Contains("Close();", window);
            Assert.Contains("if (_viewModel.IsValidationOpen) _viewModel.CancelDecisionCommand.Execute(null);", owner);
        }
        fixture.Vm.CancelDecisionCommand.Execute(null);
        await pending;

        Assert.Equal("Cancel:UserTemporaryFiles", Assert.Single(fixture.Actions.Order));
        Assert.Equal(0, fixture.Confirmation.Calls);
    }

    [Fact]
    public void Review_window_has_no_text_input_and_keeps_critical_notice()
    {
        var path = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", "Views", "CleanupReviewWindow.xaml");
        var review = XDocument.Load(path);
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        Assert.Empty(review.Descendants(wpf + "TextBox"));
        var panel = Assert.Single(review.Descendants(wpf + "StackPanel"), node => (string?)node.Attribute("Grid.Row") == "3");
        Assert.Equal("{Binding RequiresCriticalConfirmation, Converter={StaticResource BooleanToVisibilityConverter}}", (string?)panel.Attribute("Visibility"));
        Assert.Equal("{Binding CriticalConfirmationNotice}", (string?)Assert.Single(panel.Elements(wpf + "TextBlock")).Attribute("Text"));
        XElement Button(string id) => Assert.Single(review.Descendants(wpf + "Button"), node =>
            (string?)node.Attribute("AutomationProperties.AutomationId") == id);
        Assert.Equal("OUI", (string?)Button("CleanupReviewYesButton").Attribute("Content"));
        var no = Button("CleanupReviewNoButton");
        Assert.Equal("True", (string?)no.Attribute("IsDefault"));
        Assert.Equal("True", (string?)no.Attribute("IsCancel"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leftover_whose_root_remains_is_reported_as_kept_not_cleaned(bool rootDeleted)
    {
        var fixture = await Prepare(CleanupZoneId.SoftwareLeftovers);
        fixture.Actions.Handler = (preview, _) =>
        {
            var root = preview.Definition.RootPath;
            List<CleanupItemOutcome> items =
            [
                new(Path.Combine(root, "first.tmp"), CleanupItemResult.Deleted, null, null, 1),
                new(Path.Combine(root, "Network", "Cookies"), CleanupItemResult.Skipped, "Nom personnel ou sensible détecté.", null, 0),
                new(Path.Combine(root, "Service Worker", "index"), CleanupItemResult.Skipped, "Nom personnel ou sensible détecté.", null, 0)
            ];
            if (rootDeleted)
                items.Add(new(root, CleanupItemResult.Deleted, null, null, 0));

            return Task.FromResult(new CleanupStepResult(preview.Definition, CleanupStepStatus.Completed,
                1, 1, 2, 0, TimeSpan.Zero, []) { Items = items });
        };

        var pending = fixture.Run(advanced: true);
        fixture.Vm.ExecuteDecisionCommand.Execute(null);
        await pending;
        if (rootDeleted)
        {
            Assert.DoesNotContain(Kept, fixture.Vm.ReportText);
            Assert.DoesNotContain(Kept, fixture.Vm.StatusText);
        }
        else
        {
            Assert.Contains(Kept, fixture.Vm.ReportText);
            Assert.Contains(Kept, fixture.Vm.StatusText);
        }
    }

    private static async Task<CleanupViewModelTests.Fixture> Prepare(CleanupZoneId id = CleanupZoneId.UserTemporaryFiles)
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var original = Assert.Single(fixture.Previews.Items);
        var root = Path.GetFullPath("C17");
        var now = DateTimeOffset.UtcNow;
        var zone = original.Definition with
        {
            Id = id,
            RootPath = root,
            SoftwareName = id == CleanupZoneId.SoftwareLeftovers ? "C17" : null,
            IsPersonalFolder = id == CleanupZoneId.UserTemporaryFiles
        };
        var candidates = new[] { "first.tmp", "second.tmp" }.Select(name =>
            new CleanupCandidate(id, Path.Combine(root, name), name, 1, now, true, null)).ToArray();
        fixture.Previews.Items = [original with { Definition = zone, Candidates = candidates }];
        await fixture.Analyze();
        Assert.Single(fixture.Vm.Groups.SelectMany(group => group.Rows)).IsSelected = true;
        return fixture;
    }
}
