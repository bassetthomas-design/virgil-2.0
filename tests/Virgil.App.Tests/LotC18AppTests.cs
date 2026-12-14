using System.IO;
using System.Text.Json;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Interventions;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC18AppTests
{
    [Fact, Trait("Category", "Windows")]
    public async Task Helper_progress_advances_counter_while_helper_runs()
    {
        var folder = Directory.CreateTempSubdirectory("Virgil-C18-Progress-");
        var helper = new SlowHelper();
        Task? run = null;
        try
        {
            UpdatesSequenceViewModelTests.Fixture? fixture = null;
            var store = new ElevatedHelperRequestStore(() => folder.FullName, new ElevatedProtocolRoot(),
                new ElevatedProtocolFiles(), () => Guid.NewGuid().ToByteArray(), () => DateTimeOffset.UtcNow);
            var backend = new WindowsUpdateSequenceBackend(new QuietRunner(), store, helper, () => "helper");
            fixture = new UpdatesSequenceViewModelTests.Fixture(wrap: _ => new DefenderOnly(
                () => new UpdateSequenceService(backend, fixture!.Confirmation.Authority)));
            var progress = new List<string>();
            var gate = new object();
            fixture.Vm.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName != nameof(UpdatesViewModel.SequenceStepText)) return;
                lock (gate) progress.Add(fixture.Vm.SequenceStepText);
            };
            run = fixture.Vm.RunAllCommand.ExecuteAsync(null);
            fixture.Vm.ExecuteDecisionCommand.Execute(null);
            var requestPath = await helper.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var request = JsonSerializer.Deserialize<ElevatedInterventionRequest>(await File.ReadAllTextAsync(requestPath));
            Assert.NotNull(request);
            var path = requestPath.Replace(".request.json", ".progress.json", StringComparison.Ordinal);
            Assert.NotEqual(requestPath, path);
            foreach (var phase in new[] { "Première phase du helper", "Seconde phase du helper" })
            {
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new InterventionProgress { Step = phase, Nonce = request.Nonce }));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                while (true)
                {
                    lock (gate)
                        if (progress.Any(text => text.Contains(phase, StringComparison.Ordinal))) break;
                    await Task.Delay(20, timeout.Token);
                }
                Assert.False(run.IsCompleted);
            }
        }
        finally
        {
            helper.Finish.TrySetResult(0);
            if (run is not null) await run.WaitAsync(TimeSpan.FromSeconds(8));
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Targeted_upgrade_reports_each_phase_without_bulk_install()
    {
        var backend = new BulkBackend();
        var confirmation = new ConfirmationService(TimeProvider.System);
        var sequence = new UpdateSequenceService(backend, confirmation);
        var step = new UpdateSequenceStep("winget-final", "Applications", UpdateComponent.WingetFinal);
        var app = new UpdateItem { Id = "Example.Package", Name = "Example", AvailableVersion = "2.0" };
        UpdateSequenceStep[] selection = [new(app.Id, app.Name, UpdateComponent.Winget, app), step];
        var plan = confirmation.Issue(sequence.CreatePreview(selection), new(ConfirmationLevel.Reinforced, null));
        var progress = new Capture();
        await sequence.ExecuteAsync(selection, plan, progress, default);
        Assert.Equal(1, backend.Installs);
        Assert.DoesNotContain(progress.Values, p => p.StepId == UpdateSequenceService.WingetBulkId);
        Assert.Contains(progress.Values, p => p.StepId == app.Id && p.Status == "En cours");
        Assert.Contains(progress.Values, p => p.StepId == app.Id && p.Status == "Terminée");
        Assert.Contains(progress.Values, p => p.StepId == step.Id && p.Status.Contains("sans installation"));
    }

    [Fact]
    public async Task Waiting_or_running_card_never_shows_failure()
    {
        var fixture = new UpdatesSequenceViewModelTests.Fixture();
        var waiting = new TaskCompletionSource<UpdateSequenceStep>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<UpdateSequenceStepResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Backend.Handler = (step, _) =>
        {
            waiting.TrySetResult(step);
            return finish.Task;
        };
        var run = fixture.Vm.RunAllCommand.ExecuteAsync(null);
        foreach (var choice in fixture.Vm.SequenceChoices)
            choice.IsSelected = choice.Step.Component == UpdateComponent.Defender;
        fixture.Vm.ExecuteDecisionCommand.Execute(null);
        var step = await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.True(fixture.Vm.Operation.IsRunning);
            Assert.All(fixture.Vm.Operation.Steps, card =>
                Assert.DoesNotContain(card.Status, new[] { "en erreur", "En échec" }));
        }
        finally
        {
            finish.TrySetResult(new(step, false, false, "Échec de la mise à jour."));
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Contains(fixture.Vm.Operation.Steps, card => card.Status == "en erreur");
    }

    [Fact]
    public async Task Chrono_keeps_ticking_during_long_step()
    {
        var clock = new ManualClock();
        var operation = new LongOperationViewModel(() => { }, clock);
        var backend = new UpdatesSequenceViewModelTests.Backend();
        var completion = new TaskCompletionSource<UpdateSequenceStepResult>();
        backend.Handler = (_, _) => completion.Task;
        var step = new UpdateSequenceStep("windows", "Windows", UpdateComponent.Windows);
        operation.Start("Installation…", immediately: true);
        var pending = backend.ExecuteAsync(step, default);
        for (var tick = 1; tick <= 3; tick++)
        {
            clock.Tick();
            Assert.Equal($"Écoulé : 00:0{tick}", operation.Timing);
            Assert.False(pending.IsCompleted);
        }
        completion.SetResult(new(step, true, false, "Terminée"));
        await pending;
        operation.Complete("Terminée");
    }

    private sealed class SlowHelper : IElevatedProcessLauncher
    {
        public TaskCompletionSource<string> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> RunElevatedAsync(string executable, string requestPath, CancellationToken token)
        {
            Started.TrySetResult(requestPath);
            return Finish.Task;
        }
    }

    private sealed class QuietRunner : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token) =>
            Task.FromResult(new ProcessRunResult(0, request.Arguments.Last().Contains("Win32_Process") ? "\"ok\"" : "VIRGIL_CURRENT", ""));
        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Lancement inattendu.");
    }

    private sealed class DefenderOnly(Func<IUpdateSequenceService> create) : IUpdateSequenceService
    {
        public Task<IReadOnlyList<UpdateSequenceStep>> ScanAsync(IReadOnlyList<UpdateItem> apps, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<UpdateSequenceStep>>([new("defender", "Defender", UpdateComponent.Defender)]);
        public ActionPreview CreatePreview(IReadOnlyList<UpdateSequenceStep> selected) => create().CreatePreview(selected);
        public Task<UpdateSequenceResult> ExecuteAsync(IReadOnlyList<UpdateSequenceStep> selected, ConfirmedPlan? plan,
            IProgress<UpdateSequenceProgress>? progress, CancellationToken token) =>
            create().ExecuteAsync(selected, plan, progress, token);
    }

    private sealed class BulkBackend : IUpdateSequenceBackend, IDriverFinalPassBackend
    {
        public int Installs { get; private set; }

        public Task<DriverFinalPassInventory> ReadFinalApplicationsAsync(CancellationToken token) =>
            Task.FromResult(new DriverFinalPassInventory(true,
                Installs < 2 ? [new() { Id = "Example.Package", Name = "Example", AvailableVersion = "2.0" }] : [], ""));

        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token)
        {
            Assert.Equal("Example.Package", step.Id);
            Installs++;
            return Task.FromResult(new UpdateSequenceStepResult(step, true, false, "Terminée"));
        }
    }

    private sealed class Capture : IProgress<UpdateSequenceProgress>
    {
        public List<UpdateSequenceProgress> Values { get; } = [];
        public void Report(UpdateSequenceProgress value) => Values.Add(value);
    }

    private sealed class ManualClock : TimeProvider
    {
        private TimerCallback? _tick;
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Tick()
        {
            _timestamp += TimeSpan.TicksPerSecond;
            _tick?.Invoke(null);
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _tick = callback;
            return new Timer(this);
        }

        private sealed class Timer(ManualClock clock) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() => clock._tick = null;
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
