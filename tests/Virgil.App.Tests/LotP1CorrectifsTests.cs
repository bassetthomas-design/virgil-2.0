using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Processes;
using Virgil.Core.Releases;
using Virgil.Core.Reports;
using Virgil.Core.Resources;
using Virgil.Core.Settings;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotP1CorrectifsTests
{
    private const string Catalogue = "https://github.com/bassetthomas-design/virgil-2.0/releases";
    private const string MemoryInformation = "Information seulement en V1 : aucune API sûre n'est retenue.";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(false, "À jour.")]
    [InlineData(true, "Vérification impossible :")]
    public async Task T1_T2_Open_catalogue_after_check(bool failure, string status)
    {
        var source = new ReleaseSource();
        source.Result.SetResult(failure
            ? new ReleaseSourceResult.Unavailable(ReleaseFailure.OfflineOrTimeout)
            : Published("2.0.0-alpha"));
        var runner = new ReleaseRunner();
        using var vm = CreateReleaseViewModel(source, runner);
        await vm.CheckCommand.ExecuteAsync(null);

        Assert.StartsWith(status, vm.Status);
        Assert.Empty(runner.Launches);
        Assert.True(vm.OpenReleaseCommand.CanExecute(null));
        await vm.OpenReleaseCommand.ExecuteAsync(null);
        AssertLaunch(runner, Catalogue);
    }

    [Fact]
    public async Task T3_Open_tag_only_on_request_after_startup()
    {
        var source = new ReleaseSource();
        var runner = new ReleaseRunner();
        using var vm = CreateReleaseViewModel(source, runner);
        var availableAtRest = vm.OpenReleaseCommand.CanExecute(null);
        var startup = vm.StartAsync();
        Assert.False(startup.IsCompleted);
        Assert.False(vm.OpenReleaseCommand.CanExecute(null));
        Assert.Empty(runner.Launches);

        source.Result.SetResult(Published("2.0.0-beta"));
        await startup;
        Assert.Empty(runner.Launches);
        Assert.True(vm.OpenReleaseCommand.CanExecute(null));
        await vm.OpenReleaseCommand.ExecuteAsync(null);
        AssertLaunch(runner, Catalogue + "/tag/v2.0.0-beta");
        Assert.True(availableAtRest);
    }

    [Fact]
    public async Task T4_Inactive_memory_is_information_without_an_error()
    {
        // The informational branch has no runtime, restart or confirmation effects.
        var service = new ProcessActionService(null!, new ProcessProtectionPolicy(), null!, null!,
            () => DateTimeOffset.UnixEpoch, new ConfirmationService(TimeProvider.System));
        var result = await service.ExecuteAsync(ProcessActionKind.ReleaseInactiveMemory, null, null, CancellationToken.None);

        Assert.False(service.CanReleaseInactiveMemory);
        Assert.Equal(ProcessActionStatus.InformationOnly, result.Status);
        Assert.Null(result.ReadableError);
        Assert.Equal(MemoryInformation, result.Summary);
    }

    [Fact]
    public async Task T5_Resources_reports_classify_memory_information_and_keep_real_errors()
    {
        var history = new UpdatesSequenceViewModelTests.History();
        var vm = new ResourcesViewModel(null!, new InformationalMemory(), new ResourceReportBuilder(),
            history, new RecordingConfirmation());
        await vm.ReleaseInactiveMemoryCommand.ExecuteAsync(null);
        vm.ViewReportCommand.Execute(null);

        var entry = Assert.IsType<ReportEntry>(history.Report);
        Assert.Empty(entry.Errors);
        Assert.Empty(entry.ExecutedActions);
        var info = Assert.Single(entry.SkippedActions);
        Assert.Equal(ReportActionStatus.InformationOnly, info.Status);
        Assert.Equal(MemoryInformation, info.Result);
        Assert.Null(info.ReadableError);

        var session = vm.ReportText.ReplaceLineEndings("\n");
        Assert.Contains("Actions exécutées : 0\n", session);
        Assert.Contains("Informations :\n- ReleaseInactiveMemory / Mémoire inactive", session);
        Assert.DoesNotContain("Erreurs :", session);

        var failure = new ReportAction { Name = "Fermer", Status = ReportActionStatus.Failed,
            Result = "Échec", ReadableError = "Accès refusé" };
        // Include a previously stored informational action with a legacy error field.
        var export = new ReportExportService().BuildText(entry with
        {
            ExecutedActions = [failure, info with { Name = "Ancienne information", ReadableError = "Ancien détail" }]
        }, false).ReplaceLineEndings("\n");
        Assert.Contains("Actions exécutées :\n- Fermer [Failed] : Échec - erreur : Accès refusé\n\n", export);
        Assert.Contains("Actions passées :\n- Aucune\n\nInformations :\n", export);
        Assert.Contains($"Mémoire inactive [InformationOnly] : {MemoryInformation}\n", export);
        Assert.Contains($"Ancienne information [InformationOnly] : {MemoryInformation}\n", export);
        Assert.DoesNotContain("Ancien détail", export);
        Assert.Contains("Erreurs :\n- Aucune\n", export);
    }

    [Fact]
    public async Task T6_Cancellation_wins_over_progress_already_inside_the_callback()
    {
        var service = new ControlledSequence();
        var fixture = new UpdatesSequenceViewModelTests.Fixture(wrap: _ => service);
        var vm = fixture.Vm;
        var pending = StartSequence(vm);
        using var writingProgress = new ManualResetEventSlim();
        using var allowProgressWrite = new ManualResetEventSlim();
        var progress = await service.Progress.WaitAsync(Timeout);
        var progressThread = 0;
        vm.PropertyChanging += (_, args) =>
        {
            if (args.PropertyName != nameof(vm.SequenceStepText) || Environment.CurrentManagedThreadId != progressThread)
                return;
            writingProgress.Set();
            if (!allowProgressWrite.Wait(Timeout))
                throw new TimeoutException("Écriture de progression bloquée.");
        };

        // Pause inside the real callback, after its guard and before the generated setter writes.
        var write = Task.Run(() =>
        {
            progressThread = Environment.CurrentManagedThreadId;
            try { progress.Report(new(1, 1, ControlledSequence.Windows.Title, "En cours")); }
            finally { progressThread = 0; }
        });
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelling = new Thread(() =>
        {
            try
            {
                vm.CancelActiveOperation();
                cancelled.SetResult();
            }
            catch (Exception exception) { cancelled.SetException(exception); }
        }) { IsBackground = true };

        try
        {
            Assert.True(writingProgress.Wait(Timeout));
            cancelling.Start();
            // The unfixed path completes while the setter is paused. The fixed path
            // waits at the shared monitor until that setter finishes.
            Assert.True(SpinWait.SpinUntil(() => cancelled.Task.IsCompleted ||
                (cancelling.ThreadState & ThreadState.WaitSleepJoin) != 0, Timeout));
            allowProgressWrite.Set();
            await write.WaitAsync(Timeout);
            await cancelled.Task.WaitAsync(Timeout);

            Assert.True(vm.IsCancelling);
            Assert.Contains("ne peut pas être interrompue", vm.SequenceStepText);
            var acknowledged = vm.SequenceStepText;
            progress.Report(new(1, 1, ControlledSequence.Windows.Title, "Étape terminée après annulation."));
            Assert.Equal(acknowledged, vm.SequenceStepText);
        }
        finally
        {
            allowProgressWrite.Set();
            service.Finish.SetResult(new(false, true, false, [], "Annulée"));
            await pending.WaitAsync(Timeout);
        }
    }

    [Fact]
    public async Task T7_Unoffered_driver_providers_are_persisted_only_as_technical_details()
    {
        const string provider = "Fabricant Alpha";
        var service = new ControlledSequence();
        var fixture = new UpdatesSequenceViewModelTests.Fixture(wrap: _ => service);
        var pending = StartSequence(fixture.Vm);
        var unoffered = new UpdateSequenceStep("drivers-unoffered", "Pilotes sans mise à jour proposée", UpdateComponent.Driver)
            { InformationOnly = true };
        service.Finish.SetResult(new(false, false, false,
            [new(unoffered, true, false, "Aucune mise à jour proposée.") { TechnicalDetails = provider }], "Terminée"));
        await pending.WaitAsync(Timeout);

        var entry = Assert.IsType<ReportEntry>(fixture.History.Report);
        var action = Assert.Single(entry.SkippedActions, value => value.Name == unoffered.Title);
        Assert.Contains(provider, action.TechnicalDetails);
        var exporter = new ReportExportService();
        Assert.DoesNotContain(provider, exporter.BuildText(entry, false));
        Assert.Contains(provider, exporter.BuildText(entry, true));
    }

    private static Task StartSequence(UpdatesViewModel vm)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineProgressContext());
        try
        {
            var pending = vm.RunAllCommand.ExecuteAsync(null);
            vm.ExecuteDecisionCommand.Execute(null);
            return pending;
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private sealed class InlineProgressContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private sealed class ControlledSequence : IUpdateSequenceService
    {
        public static readonly UpdateSequenceStep Windows = new("software", "Windows Update", UpdateComponent.Windows);
        private readonly TaskCompletionSource<IProgress<UpdateSequenceProgress>> _progress =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IProgress<UpdateSequenceProgress>> Progress => _progress.Task;
        public TaskCompletionSource<UpdateSequenceResult> Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<UpdateSequenceStep>> ScanAsync(IReadOnlyList<UpdateItem> apps, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<UpdateSequenceStep>>([Windows]);

        public ActionPreview CreatePreview(IReadOnlyList<UpdateSequenceStep> selected) =>
            new("p1-fixture", "Windows Update", RiskLevel.Low, [], new Dictionary<string, string>(),
                [], false, false, Reversibility.None, []);

        public Task<UpdateSequenceResult> ExecuteAsync(IReadOnlyList<UpdateSequenceStep> selected, ConfirmedPlan? plan,
            IProgress<UpdateSequenceProgress>? progress, CancellationToken token)
        {
            _progress.SetResult(progress ?? throw new InvalidOperationException("Progression requise."));
            return Finish.Task;
        }
    }

    private sealed class InformationalMemory : IProcessActionService
    {
        public bool CanReleaseInactiveMemory => false;
        public Task<ProcessActionResult> ExecuteAsync(ProcessActionKind action, ProcessResourceInfo? target,
            ConfirmedPlan? plan, CancellationToken cancellationToken) => Task.FromResult(new ProcessActionResult
            {
                Action = action, Target = "Mémoire inactive", Status = ProcessActionStatus.InformationOnly,
                Summary = MemoryInformation, ReadableError = "Ancien détail informatif"
            });

        public ProcessActionResult Skip(ProcessActionKind action, string target) => throw new NotSupportedException();
    }

    private static ReleaseSourceResult.Published Published(string version) =>
        new([new(SemanticVersion.Parse(version)!, DateTimeOffset.UnixEpoch, new Uri(Catalogue + "/tag/v" + version))]);

    private static VirgilReleaseViewModel CreateReleaseViewModel(ReleaseSource source, ReleaseRunner runner)
    {
        var settings = new ReleaseSettings();
        var version = new ApplicationVersionService(new InstalledVersion());
        return new(new VirgilReleaseChecker(source, version, settings, TimeProvider.System), version, settings, runner);
    }

    private static void AssertLaunch(ReleaseRunner runner, string expected)
    {
        var launch = Assert.Single(runner.Launches);
        Assert.Equal(expected, launch.FileName);
        Assert.True(launch.UseShellExecute);
        Assert.Empty(launch.Arguments);
        Assert.Null(launch.RawArguments);
        Assert.Null(launch.Verb);
        Assert.False(launch.WaitForExit);
    }

    private sealed class ReleaseSource : IVirgilReleaseSource
    {
        public TaskCompletionSource<ReleaseSourceResult> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ReleaseSourceResult> ReadAsync(CancellationToken ct) => Result.Task;
    }

    private sealed class ReleaseSettings : ISettingsService
    {
        public VirgilSettings Current { get; private set; } = new();
        public Task SaveAsync(VirgilSettings settings, CancellationToken ct)
        {
            Current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class InstalledVersion : IApplicationVersionSource
    {
        public string ReadInformationalVersion() => "2.0.0-alpha";
    }

    private sealed class ReleaseRunner : IProcessRunner
    {
        public List<ProcessLaunchRequest> Launches { get; } = [];
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken ct)
        {
            Launches.Add(request);
            return Task.FromResult(new ProcessLaunchResult(true, null));
        }
    }
}
