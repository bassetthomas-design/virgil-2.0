using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Virgil.App.Animation;
using Virgil.App.Hosting;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Processes;
using Virgil.Core.Releases;
using Virgil.Core.Reports;
using Virgil.Core.Resources;
using Virgil.Infrastructure.Storage;
using Xunit;

namespace Virgil.Tests;

public sealed class LotRS1ResourcesActionsTests
{
    private const string Blocked = "Une opération Virgil est en cours. L'arrêt du PC est bloqué.";
    private const string Failed = "L'arrêt du PC n'a pas pu être lancé.";

    [Fact]
    public async Task EachClickAsksBeforeIssuingAPlanOrRequestingShutdown()
    {
        var fixture = new Fixture();
        var confirmation = false;
        fixture.Model.ShutdownConfirmationRequested += () =>
        {
            Assert.True(fixture.Model.IsBusy);
            Assert.Empty(fixture.Confirmation.Previews);
            Assert.Empty(fixture.Shutdown.Plans);
            fixture.DialogRequests++;
            return confirmation;
        };

        await fixture.ClickShutdown();
        Assert.Equal("Arrêt du PC annulé.", fixture.Model.StatusText);
        Assert.Empty(fixture.Shutdown.Plans);
        Assert.True(fixture.Model.IsIdle);

        confirmation = true;
        await fixture.ClickShutdown();

        Assert.Equal(2, fixture.DialogRequests);
        var preview = Assert.Single(fixture.Confirmation.Previews);
        var plan = Assert.Single(fixture.Shutdown.Plans);
        Assert.Equal("resources.full-shutdown", preview.ActionId);
        Assert.Equal(ConfirmationLevel.Simple, plan?.ConfirmationLevel);
        Assert.True(fixture.Confirmation.Gate.Validate(plan, preview).IsAccepted);
        Assert.Equal("Arrêt complet du PC demandé.", fixture.Model.StatusText);
        Assert.True(fixture.Model.IsIdle);
    }

    [Fact]
    public async Task BlocksShutdownWhileResourcesIsBusy()
    {
        var fixture = new Fixture();
        fixture.SubscribeToConfirmation();
        var pending = new TaskCompletionSource<ResourceAnalysisReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Monitor.Pending = pending.Task;
        var analysis = fixture.Model.AnalyzeCommand.ExecuteAsync(null);
        try
        {
            Assert.False(fixture.Model.IsIdle);
            await fixture.ClickShutdown();
            AssertBlocked(fixture, 0);
        }
        finally
        {
            pending.SetResult(new());
            await analysis;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChecksOtherModulesBeforeAndAfterConfirmation(bool busyInitially)
    {
        var busy = busyInitially;
        var fixture = new Fixture(otherOperation: () => busy);
        fixture.Model.ShutdownConfirmationRequested += () =>
        {
            fixture.DialogRequests++;
            busy = true;
            return true;
        };

        await fixture.ClickShutdown();

        AssertBlocked(fixture, busyInitially ? 0 : 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "Windows")]
    public async Task CompositionBlocksShutdownDuringStartupChangeWithoutRefresh(bool changingBeforeConfirmation)
    {
        var runner = new RecordingRunner();
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var services = new ServiceCollection().AddVirgilServices().AddVirgilViews();
        services.AddSingleton(new VirgilPaths(root, root));
        services.AddSingleton<VirgilReleaseChecker>();
        services.AddSingleton<IProcessRunner>(runner);
        await using var provider = services.BuildServiceProvider();
        var startup = provider.GetRequiredService<StartupViewModel>();
        var resources = provider.GetRequiredService<ResourcesViewModel>();
        startup.IsChanging = changingBeforeConfirmation;
        var dialogs = 0;
        resources.ShutdownConfirmationRequested += () =>
        {
            dialogs++;
            startup.IsChanging = true;
            return true;
        };

        await resources.ShutdownComputerCommand.ExecuteAsync(null);

        Assert.False(startup.IsRefreshing);
        Assert.Equal(changingBeforeConfirmation ? 0 : 1, dialogs);
        Assert.Equal(Blocked, resources.StatusText);
        Assert.Empty(runner.Launches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BlocksShutdownWhileAResourcesOverlayIsOpen(bool validation)
    {
        var fixture = new Fixture();
        fixture.SubscribeToConfirmation();
        if (validation)
        {
            var pending = fixture.Model.RestartExplorerCommand.ExecuteAsync(null);
            try
            {
                Assert.True(fixture.Model.IsValidationOpen);
                await fixture.ClickShutdown();
                AssertBlocked(fixture, 0);
            }
            finally
            {
                fixture.Model.TryCloseOverlay();
                await pending;
            }
        }
        else
        {
            await fixture.Model.ReleaseInactiveMemoryCommand.ExecuteAsync(null);
            fixture.Model.ViewReportCommand.Execute(null);
            Assert.True(fixture.Model.IsReportOpen);
            await fixture.ClickShutdown();
            AssertBlocked(fixture, 0);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task ShowsErrorIfServiceIsMissingFailsThrowsOrConsentIsRefused(
        bool hasService, bool throws, bool consentRefused)
    {
        var fixture = new Fixture(hasService);
        fixture.SubscribeToConfirmation();
        fixture.Shutdown.Succeeds = false;
        fixture.Shutdown.Throws = throws;
        fixture.Confirmation.Refuse = consentRefused;

        await fixture.ClickShutdown();

        Assert.Equal(Failed, fixture.Model.StatusText);
        Assert.Equal(Failed, fixture.Message);
        Assert.Equal(VirgilCoreState.Error, fixture.Model.MiniCoreState);
        Assert.Equal(hasService && !consentRefused ? 1 : 0, fixture.Shutdown.Plans.Count);
        Assert.True(fixture.Model.IsIdle);
    }

    [Theory]
    [InlineData(ProcessActionStatus.InformationOnly, true)]
    [InlineData(ProcessActionStatus.Cancelled, false)]
    [InlineData(ProcessActionStatus.Failed, false)]
    public async Task InactiveMemoryKeepsTheInformationalActionAndRequestsTheDialogOnlyOnSuccess(
        ProcessActionStatus status, bool showDialog)
    {
        var fixture = new Fixture();
        fixture.Actions.Status = status;
        fixture.Model.InactiveMemoryInfoRequested += (_, _) =>
        {
            fixture.DialogRequests++;
            Assert.Single(fixture.History.Saved);
        };

        await fixture.Model.ReleaseInactiveMemoryCommand.ExecuteAsync(null);

        var action = Assert.Single(fixture.Actions.Calls);
        Assert.Equal((ProcessActionKind.ReleaseInactiveMemory, (ProcessResourceInfo?)null, (ConfirmedPlan?)null), action);
        var report = Assert.Single(fixture.History.Saved);
        Assert.Equal("Information seulement. Aucune action mémoire exécutée.", fixture.Model.StatusText);
        Assert.Equal("Mémoire inactive : information seulement.\nAucun boost RAM magique.\nAucune action exécutée.", fixture.Message);
        Assert.Equal(showDialog ? 1 : 0, fixture.DialogRequests);
        if (showDialog)
            Assert.Equal(ReportActionStatus.InformationOnly, Assert.Single(report.SkippedActions).Status);
    }

    [Fact]
    public void XamlPlacesShutdownAfterTheSafeguardsAndMakesCancelTheDefault()
    {
        var resources = LoadView("ResourcesView.xaml");
        var shutdown = FindButton(resources, "ShutdownComputerButton");
        Assert.Contains("Aucun redémarrage forcé.", (string?)shutdown.ElementsBeforeSelf().Last().Attribute("Text"));
        Assert.Equal("GARDE-FOUS", (string?)shutdown.ElementsBeforeSelf().Reverse().Skip(1).First().Attribute("Text"));
        Assert.Equal("Éteindre complètement le PC", (string?)shutdown.Attribute("AutomationProperties.Name"));
        Assert.Equal("{Binding IsIdle}", (string?)shutdown.Attribute("IsEnabled"));
        Assert.Equal("{Binding ShutdownComputerCommand}", (string?)shutdown.Attribute("Command"));

        var dialog = LoadView("ResourcesDialogWindow.xaml");
        var cancel = FindButton(dialog, "CancelShutdownButton");
        Assert.Equal("ANNULER", (string?)cancel.Attribute("Content"));
        Assert.Equal("True", (string?)cancel.Attribute("IsDefault"));
        Assert.Equal("True", (string?)cancel.Attribute("IsCancel"));
    }

    private static void AssertBlocked(Fixture fixture, int dialogs)
    {
        Assert.Equal(Blocked, fixture.Model.StatusText);
        Assert.Equal(Blocked, fixture.Message);
        Assert.Equal(dialogs, fixture.DialogRequests);
        Assert.Empty(fixture.Confirmation.Previews);
        Assert.Empty(fixture.Shutdown.Plans);
    }

    private static XDocument LoadView(string name) =>
        XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App", "Views", name));

    private static XElement FindButton(XDocument document, string name)
    {
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        return Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "Button" && (string?)element.Attribute(xaml + "Name") == name);
    }

    private sealed class Fixture
    {
        public FakeMonitor Monitor { get; } = new();
        public FakeActions Actions { get; } = new();
        public FakeHistory History { get; } = new();
        public FakeShutdown Shutdown { get; } = new();
        public RecordingConfirmation Confirmation { get; } = new();
        public ResourcesViewModel Model { get; }
        public string? Message { get; private set; }
        public int DialogRequests { get; set; }

        public Fixture(bool hasService = true, Func<bool>? otherOperation = null)
        {
            Model = new(Monitor, Actions, new ResourceReportBuilder(), History, Confirmation,
                hasService ? Shutdown : null, otherOperation);
            Model.VirgilMessageRequested += message => Message = message;
        }

        public Task ClickShutdown() => Model.ShutdownComputerCommand.ExecuteAsync(null);

        public void SubscribeToConfirmation() => Model.ShutdownConfirmationRequested += () =>
        {
            DialogRequests++;
            return true;
        };
    }

    private sealed class RecordingConfirmation : IConfirmationService
    {
        public ConfirmationService Gate { get; } = new(TimeProvider.System);
        public List<ActionPreview> Previews { get; } = [];
        public bool Refuse { get; set; }

        public ConfirmedPlan Issue(ActionPreview preview, ConfirmationConsent consent)
        {
            Previews.Add(preview);
            return Refuse ? throw new ConfirmationRefusedException() : Gate.Issue(preview, consent);
        }
    }

    private sealed class FakeShutdown : IFullShutdownRequester
    {
        public List<ConfirmedPlan?> Plans { get; } = [];
        public bool Succeeds { get; set; } = true;
        public bool Throws { get; set; }

        public Task<bool> RequestAsync(ConfirmedPlan? plan, CancellationToken cancellationToken)
        {
            Plans.Add(plan);
            return Throws ? throw new InvalidOperationException() : Task.FromResult(Succeeds);
        }
    }

    private sealed class RecordingRunner : IProcessRunner
    {
        public List<ProcessLaunchRequest> Launches { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken)
        {
            Launches.Add(request);
            return Task.FromResult(new ProcessLaunchResult(true, 0));
        }
    }

    private sealed class FakeMonitor : IResourceMonitoringService
    {
        public Task<ResourceAnalysisReport> Pending { get; set; } = Task.FromResult(new ResourceAnalysisReport());

        public Task<ResourceAnalysisReport> AnalyzeAsync(ResourceAnalysisRequest request,
            IProgress<ResourceProgress>? progress, CancellationToken cancellationToken) => Pending;
    }

    private sealed class FakeActions : IProcessActionService
    {
        public bool CanReleaseInactiveMemory => false;
        public ProcessActionStatus Status { get; set; } = ProcessActionStatus.InformationOnly;
        public List<(ProcessActionKind Action, ProcessResourceInfo? Target, ConfirmedPlan? Plan)> Calls { get; } = [];

        public Task<ProcessActionResult> ExecuteAsync(ProcessActionKind action, ProcessResourceInfo? target,
            ConfirmedPlan? plan, CancellationToken cancellationToken)
        {
            Calls.Add((action, target, plan));
            return Task.FromResult(new ProcessActionResult { Action = action, Status = Status, Summary = "Mémoire inactive" });
        }

        public ProcessActionResult Skip(ProcessActionKind action, string target) => throw new NotSupportedException();
    }

    private sealed class FakeHistory : IReportHistoryService
    {
        public List<ReportEntry> Saved { get; } = [];

        public Task<ReportSaveResult> SaveAsync(ReportEntry report, CancellationToken cancellationToken)
        {
            Saved.Add(report);
            return Task.FromResult(new ReportSaveResult { Success = true });
        }

        public Task<ReportHistoryLoadResult> LoadAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReportEntry?> GetLatestAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReportEntry?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
