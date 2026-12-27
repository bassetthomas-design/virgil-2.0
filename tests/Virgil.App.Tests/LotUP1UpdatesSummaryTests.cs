using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Reports;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotUP1UpdatesSummaryTests
{
    [Fact]
    public async Task Run_all_shows_the_short_summary_after_completion_and_keeps_the_full_report()
    {
        var fixture = new UpdatesSequenceViewModelTests.Fixture();
        var vm = fixture.Vm;
        var messages = new List<string>();
        var requests = new List<IReadOnlyList<string>>();
        vm.VirgilMessageRequested += messages.Add;
        vm.ManualSummaryRequested += lines =>
        {
            Assert.False(vm.Operation.IsRunning);
            Assert.False(vm.Operation.ShowStepDetails);
            Assert.NotNull(fixture.History.Report);
            requests.Add(lines);
        };

        var running = vm.RunAllCommand.ExecuteAsync(null);
        vm.ExecuteDecisionCommand.Execute(null);
        await running;

        var report = Assert.IsType<ReportEntry>(fixture.History.Report);
        Assert.Equal(report.SimpleView, vm.Operation.FinalSummary);
        Assert.NotEmpty(vm.Operation.Steps);
        Assert.NotEqual(vm.Operation.FinalSummary, vm.Operation.DisplayedFinalSummary);
        Assert.Equal(3, vm.Operation.DisplayedFinalSummary.Split('\n').Length);
        Assert.Equal(vm.Operation.DisplayedFinalSummary, messages.Last());
        Assert.Contains("Le détail complet est dans « Voir le rapport ».", messages.Last());
        Assert.Contains("Steam — à faire dans Steam", Assert.Single(requests));

        var next = vm.RunAllCommand.ExecuteAsync(null);
        Assert.True(vm.Operation.ShowStepDetails);
        Assert.Null(vm.Operation.ShortFinalSummary);
        vm.SkipDecisionCommand.Execute(null);
        await next;
        Assert.Single(requests);
    }

    [Fact]
    public async Task Successful_sequence_without_remaining_items_does_not_request_a_window()
    {
        var fixture = new UpdatesSequenceViewModelTests.Fixture(wrap: service => new CurrentSequence(service));
        var modalRequests = 0;
        var vm = fixture.Vm;
        vm.ManualSummaryRequested += _ => modalRequests++;
        var running = vm.RunAllCommand.ExecuteAsync(null);
        vm.ExecuteDecisionCommand.Execute(null);
        await running;
        Assert.Equal(0, modalRequests);
        Assert.Contains("Rien à faire de votre côté.", vm.Operation.DisplayedFinalSummary);
        Assert.False(vm.Operation.ShowStepDetails);
    }

    [Fact]
    public void Panel_uses_short_properties_and_the_view_opens_the_scrollable_modal()
    {
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var root = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App");
        var panel = XDocument.Load(Path.Combine(root, "Controls", "OperationProgressPanel.xaml"));
        var steps = Assert.Single(panel.Descendants(wpf + "ItemsControl"));
        Assert.Equal("{Binding Steps}", (string?)steps.Attribute("ItemsSource"));
        Assert.StartsWith("{Binding ShowStepDetails,", (string?)steps.Attribute("Visibility"));
        var text = panel.Descendants(wpf + "TextBlock").ToArray();
        Assert.Equal(7, text.Count(block => block.Attribute("Foreground") is not null));
        Assert.Single(text, block => (string?)block.Attribute("Text") == "{Binding DisplayedFinalSummary}");

        var view = File.ReadAllText(Path.Combine(root, "Views", "UpdatesView.xaml.cs"));
        Assert.Contains("viewModel.ManualSummaryRequested += ShowManualSummary", view);
        Assert.Contains("dialog.ShowDialog()", view);
        var dialog = XDocument.Load(Path.Combine(root, "Views", "ManualUpdatesSummaryWindow.xaml"));
        var scroll = Assert.Single(dialog.Descendants(wpf + "ScrollViewer"));
        var button = Assert.Single(dialog.Descendants(wpf + "Button"));
        Assert.Equal("1", (string?)scroll.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)button.Attribute("Grid.Row"));
        Assert.Equal("Fermer", (string?)button.Attribute("Content"));
        Assert.Equal("True", (string?)button.Attribute("IsCancel"));
    }

    [Fact]
    public void Update_history_shows_short_rows_and_keeps_full_technical_details()
    {
        const string url = "https://example.com/pilote";
        const string failure = "Aucun installeur applicable (0x8A150010).";
        const string firstDriver = "oem1.inf 15.0 • NVIDIA — fiche";
        const string secondDriver = "oem2.inf 16.0 • NVIDIA — fiche";
        var report = new ReportEntry
        {
            Kind = ReportKind.Updates, Title = "Tout mettre à jour", Summary = "Contrôle final effectué : " + url,
            SimpleView = "Contrôle final effectué : " + url + "\nMicrosoft Defender : à jour — version à vérifier.\n"
                + "Pilotes\n• " + firstDriver + " : non pris en charge automatiquement — " + url
                + "\n• " + secondDriver + " : non pris en charge automatiquement — " + url
                + "\nMicrosoft Defender\n• Signatures Microsoft Defender : Terminée — version à vérifier."
                + "\nApplications • Éditeur 1.0 : non sélectionné",
            ProposedActions = [new() { Name = "WinRAR" }],
            ExecutedActions = [new() { Name = "WinRAR", Status = ReportActionStatus.Failed, Result = failure },
                new() { Name = "Signatures Microsoft Defender", Status = ReportActionStatus.Executed, Result = "version à vérifier." }],
            SkippedActions = [new() { Name = firstDriver, Result = url }, new() { Name = secondDriver, Result = url }],
            Errors = ["WinRAR : " + failure]
        };
        var vm = new ReportsHistoryViewModel(new UpdatesSequenceViewModelTests.History(),
            new ReportExportService(), null!);
        vm.ShowTransientReport(report);
        Assert.Contains("Résumé : Contrôle final effectué.", vm.SimpleDetails);
        Assert.DoesNotContain("Microsoft Defender —", vm.SimpleDetails);
        Assert.Contains("Éditeur — non sélectionné", vm.SimpleDetails);
        Assert.DoesNotContain("version à vérifier", vm.SimpleDetails);
        Assert.DoesNotContain(url, vm.SimpleDetails);
        Assert.Equal("Pilotes NVIDIA — information", vm.SkippedActions);
        Assert.Equal("WinRAR — en échec", vm.Errors);
        Assert.Equal("Microsoft Defender — à jour", vm.ExecutedActions);
        Assert.Equal("Aucune", vm.ProposedActions);
        Assert.Contains(report.SimpleView, vm.TechnicalDetails);
        Assert.Contains(failure, vm.TechnicalDetails);

        vm.ShowTransientReport(report with { Kind = ReportKind.Cleanup });
        Assert.Contains(report.SimpleView, vm.SimpleDetails);
        Assert.Contains(url, vm.SkippedActions);
        Assert.Contains(failure, vm.Errors);
        Assert.Equal("Aucun détail technique supplémentaire.", vm.TechnicalDetails);
    }

    [Theory]
    [InlineData("non lancée", false, true)]
    [InlineData("non lancée", true, true)]
    [InlineData("non sélectionné", false, true)]
    [InlineData("non sélectionné", true, true)]
    [InlineData("reste à installer", false, false)]
    [InlineData("reste à installer", true, false)]
    [InlineData("reste à installer", false, true)]
    [InlineData("reste à installer", true, true)]
    public void Mixed_history_keeps_the_windows_offer_that_needs_action(string pendingStatus, bool reverse, bool includeActions)
    {
        const string installed = "Microsoft Update • Logiciel recommandé : Mise à jour cumulative";
        const string pending = "Windows Update seul • Logiciel facultatif : Mise à jour complémentaire";
        var pendingPrefix = pendingStatus == "non sélectionné" ? "Windows Update : logiciels • " : "• ";
        var windowsLines = new[] { $"• {installed} : à jour — Installation vérifiée.", $"{pendingPrefix}{pending} : {pendingStatus}" };
        if (reverse) Array.Reverse(windowsLines);

        var executed = new List<ReportAction>
        {
            new() { Name = "Éditeur", Status = ReportActionStatus.Executed },
            new() { Name = "WinRAR", Status = ReportActionStatus.Failed }
        };
        if (includeActions) executed.Add(new() { Name = installed, Status = ReportActionStatus.Executed });
        if (includeActions && pendingStatus == "reste à installer")
            executed.Add(new() { Name = pending, Status = ReportActionStatus.Partial });
        if (reverse) executed.Reverse();

        var report = new ReportEntry
        {
            Kind = ReportKind.Updates, Title = "Tout mettre à jour", Summary = "Contrôle final effectué.",
            SimpleView = "Contrôle final effectué.\nWindows Update : logiciels : à jour\n" + string.Join("\n", windowsLines),
            ExecutedActions = executed,
            SkippedActions = includeActions && pendingStatus == "non lancée"
                ? [new() { Name = pending, Status = ReportActionStatus.Skipped }] : [],
            Errors = ["WinRAR : Aucun installeur applicable."]
        };
        var vm = new ReportsHistoryViewModel(new UpdatesSequenceViewModelTests.History(), new ReportExportService(), null!);
        vm.ShowTransientReport(report);

        Assert.Contains("Éditeur —", vm.ExecutedActions);
        Assert.Equal("WinRAR — en échec", vm.Errors);
        var simplified = string.Join("\n", vm.SimpleDetails, vm.ProposedActions, vm.ExecutedActions, vm.SkippedActions, vm.Errors);
        var windows = Assert.Single(simplified.Split('\n'), line => line.StartsWith("Windows Update —", StringComparison.Ordinal));
        Assert.Equal($"Windows Update — {pendingStatus}", windows);
        Assert.Contains(report.SimpleView, vm.TechnicalDetails);
    }

    [Fact]
    public void Verified_defender_does_not_hide_an_actual_failure()
    {
        var vm = new ReportsHistoryViewModel(new UpdatesSequenceViewModelTests.History(), new ReportExportService(), null!);
        vm.ShowTransientReport(new()
        {
            Kind = ReportKind.Updates, Title = "Tout mettre à jour", Summary = "Contrôle final effectué.",
            SimpleView = "Contrôle final effectué.\nMicrosoft Defender : à jour — version à vérifier.",
            ExecutedActions = [new() { Name = "Signatures Microsoft Defender", Status = ReportActionStatus.Failed }]
        });

        Assert.Equal("Microsoft Defender — en échec", vm.ExecutedActions);
        Assert.DoesNotContain("Microsoft Defender —", vm.SimpleDetails);
    }

    private sealed class CurrentSequence(IUpdateSequenceService previews) : IUpdateSequenceService
    {
        private static readonly UpdateSequenceStep Defender = new("defender", "Signatures Microsoft Defender", UpdateComponent.Defender);
        public Task<IReadOnlyList<UpdateSequenceStep>> ScanAsync(IReadOnlyList<UpdateItem> apps, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<UpdateSequenceStep>>([Defender]);

        public Virgil.Contracts.Actions.ActionPreview CreatePreview(IReadOnlyList<UpdateSequenceStep> selected) =>
            previews.CreatePreview(selected);

        public Task<UpdateSequenceResult> ExecuteAsync(IReadOnlyList<UpdateSequenceStep> selected, Virgil.Core.Actions.ConfirmedPlan? plan,
            IProgress<UpdateSequenceProgress>? progress, CancellationToken token) =>
            Task.FromResult(new UpdateSequenceResult(false, false, false,
                [new(Defender, true, false, "version à vérifier") { VerifiedStatus = "à jour" }], "")
            { Verifications = [new(UpdateComponent.Defender, "à jour", "version à vérifier")] });
    }
}
