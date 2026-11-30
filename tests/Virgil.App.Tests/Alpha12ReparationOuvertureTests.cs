using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.App.Views;
using Virgil.Contracts;
using Virgil.Core.Actions;
using Virgil.Core.Interventions;
using Xunit;

namespace Virgil.Tests;

public sealed class Alpha12ReparationOuvertureTests
{
    private const string Hint = "Réparations avancées (cache du Microsoft Store, vérification du disque au redémarrage, remise à zéro de Windows Update) : bouton « TOUTES LES RÉPARATIONS », puis bas des sections SYSTÈME et STOCKAGE.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Windows")]
    public Task CatalogueLoadsOnceUnlessAReportExists(bool verifyFirst) => ThemeContrastTests.OnSta(async () =>
    {
        var diagnostic = new CountingDiagnostic();
        var execution = new Execution();
        var vm = new InterventionsViewModel(diagnostic, execution, new InterventionReportBuilder(),
            new CleanupViewModelTests.FakeHistory(), new ConfirmationService(TimeProvider.System));
        if (verifyFirst)
        {
            var verify = vm.VerifyHealthCommand.ExecuteAsync(null);
            vm.ExecuteDecisionCommand.Execute(null);
            await verify;
            vm.CloseReportCommand.Execute(null);
        }

        var status = vm.StatusText;
        var view = new InterventionsView(vm);
        using var presentation = new HwndSource(new HwndSourceParameters("Réparation C13")
        { Width = 1500, Height = 900, PositionX = -20000, PositionY = -20000, WindowStyle = unchecked((int)0x90000000) });
        presentation.RootVisual = view;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (verifyFirst)
        {
            Assert.Equal(status, vm.StatusText);
        }
        else
        {
            var elapsed = Stopwatch.StartNew();
            while ((vm.IsBusy || vm.SystemItems.Count == 0) && elapsed.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(20);
            Assert.True(!vm.IsBusy && vm.SystemItems.Count > 0,
                $"Catalogue chargé attendu ; état « {vm.StatusText} », système : {vm.SystemItems.Count}, stockage : {vm.StorageItems.Count}.");
            Assert.True(Assert.Single(vm.SystemItems, item => item.Diagnostic.Definition.Title == "Réinitialiser le cache du Microsoft Store").IsAvailable);
            Assert.True(Assert.Single(vm.SystemItems, item => item.Diagnostic.Definition.Title == "Remettre à zéro Windows Update").IsAvailable);
            Assert.True(Assert.Single(vm.StorageItems, item => item.Diagnostic.Definition.Title == "Planifier la vérification du disque système au prochain redémarrage").IsAvailable);
        }

        Assert.Equal(1, diagnostic.Calls);
        Assert.Equal(verifyFirst ? 1 : 0, execution.Calls);
        Assert.False(vm.IsValidationOpen);
        view.Visibility = Visibility.Collapsed;
        view.Visibility = Visibility.Visible;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(1, diagnostic.Calls);
        if (verifyFirst) Assert.Equal(status, vm.StatusText);
        AssertHint();
    });

    [Fact]
    public void AdvancedRepairsHintFollowsButtonRow() => AssertHint();

    private static void AssertHint()
    {
        var xml = XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src/Virgil.App/Views/InterventionsView.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var hint = Assert.Single(xml.Descendants(), node => (string?)node.Attribute(x + "Name") == "AdvancedRepairsHint");
        Assert.Equal("TextBlock", hint.Name.LocalName);
        Assert.Equal("StackPanel", hint.Parent?.Name.LocalName);
        var row = Assert.IsType<XElement>(hint.PreviousNode is XText whitespace ? whitespace.PreviousNode : hint.PreviousNode);
        Assert.Equal("WrapPanel", row.Name.LocalName);
        Assert.Contains(row.Elements(), node => (string?)node.Attribute(x + "Name") == "ShowAllRepairsButton");
        Assert.Equal("{StaticResource VirgilHudSecondaryText}", (string?)hint.Attribute("Style"));
        Assert.Equal("Wrap", (string?)hint.Attribute("TextWrapping"));
        Assert.Equal(Hint, (string?)hint.Attribute("Text"));
        Assert.Null(hint.Attribute("Visibility"));
    }

    private sealed class CountingDiagnostic : IInterventionDiagnosticService
    {
        private readonly InterventionDiagnosticService _service = new(new InterventionCatalog(), _ => true,
            () => @"C:\Windows\System32", _ => [], () => []);
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        public Task<InterventionDiagnostic> DiagnoseAsync(InterventionId id, CancellationToken token) =>
            _service.DiagnoseAsync(id, token);

        public Task<IReadOnlyList<InterventionDiagnostic>> DiagnoseAllAsync(CancellationToken token)
        {
            Interlocked.Increment(ref _calls);
            return _service.DiagnoseAllAsync(token);
        }
    }

    private sealed class Execution : IInterventionExecutionService
    {
        public int Calls { get; private set; }
        public Task<InterventionExecutionResult> ExecuteAsync(InterventionDiagnostic diagnostic, ConfirmedPlan? plan, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new InterventionExecutionResult
            {
                Action = diagnostic.Definition, Status = InterventionStatus.Completed,
                SummaryOutput = "VIRGIL|SFC|OK|Aucune anomalie détectée"
            });
        }

        public InterventionExecutionResult Skip(InterventionDiagnostic diagnostic) => throw new NotSupportedException();
        public InterventionExecutionResult Cancel(InterventionDiagnostic diagnostic) => throw new NotSupportedException();
        public InterventionSessionReport CreateReport(DateTimeOffset startedAt, IReadOnlyList<InterventionDiagnostic> proposedActions,
            IReadOnlyList<InterventionExecutionResult> results, IReadOnlyList<string> errors) =>
            new() { StartedAt = startedAt, ProposedActions = proposedActions, Results = results, Errors = errors };
    }
}
