using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LauncherShutdownTests
{
    [Theory, Trait("Category", "Safety")]
    [InlineData("child")]
    [InlineData("library")]
    [InlineData("library-forward-slashes")]
    [InlineData("unknown")]
    public async Task Running_game_blocks_launcher_shutdown(string kind)
    {
        var state = new Backend();
        state.Snapshot = kind switch
        {
            "child" => state.Snapshot with { Processes = [new(1, 0, "C:/Steam/steam.exe"), new(2, 1, "C:/Games/game.exe")] },
            "library-forward-slashes" => state.Snapshot with { Processes = [new(1, 0, "C:/Steam/steam.exe"), new(2, 0, @"C:\Steam\steamapps\common\Game\game.exe")], LibraryRoots = ["C:/Steam/steamapps/common/"] },
            "library" => state.Snapshot with { Processes = [new(1, 0, "C:/Steam/steam.exe"), new(2, 0, @"C:\Steam\steamapps\common\Game\game.exe")] },
            _ => state.Snapshot with { IsComplete = false }
        };
        var result = await Execute(state, new Clock());
        Assert.Empty(state.Commands);
        Assert.Contains(result.Steps, s => s.WasSkipped && !s.Succeeded && s.Message.Contains("jeu en cours", StringComparison.Ordinal));
    }

    [Theory, Trait("Category", "Safety")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Launcher_is_never_force_closed_after_15_seconds(bool exits)
    {
        var backend = new Backend();
        var clock = new Clock();
        var pending = Execute(backend, clock);
        Assert.Equal(new[] { false }, backend.Commands);
        var firstArming = await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(14));
        await clock.WaitForArmingAsync(firstArming);
        Assert.False(pending.IsCompleted);
        Assert.Single(backend.Commands);
        if (exits) backend.Snapshot = backend.Snapshot with { Processes = [] };
        clock.Advance(TimeSpan.FromSeconds(1));
        var result = await WaitForShutdownAsync(pending);
        Assert.Equal(new[] { false }, backend.Commands);
        if (!exits) Assert.Contains(result.Steps, s => s.VerifiedStatus == "non lancée");
    }

    [Fact, Trait("Category", "Safety")]
    public async Task Launcher_shutdown_refuses_processes_outside_catalog()
    {
        var backend = new Backend();
        var result = await Execute(backend, new Clock(), "notepad");
        Assert.Empty(backend.Commands);
        Assert.True(result.WasRefused);
        Assert.Equal(0, backend.Reads);
    }

    [Theory, Trait("Category", "Safety")]
    [InlineData("missing")]
    [InlineData("expired")]
    [InlineData("consumed")]
    public async Task Launcher_shutdown_requires_confirmed_plan(string kind)
    {
        var backend = new Backend { Snapshot = new(true, [], [@"C:\Steam\steamapps\common"]) };
        var clock = new Clock();
        var authority = new ConfirmationService(clock);
        var service = new UpdateSequenceService(new SequenceBackend(), authority, launcherShutdown: new(backend, clock));
        UpdateSequenceStep[] selected = [SteamStep];
        var plan = kind == "missing" ? null : authority.Issue(service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null));
        if (kind == "expired") clock.Advance(TimeSpan.FromMinutes(11));
        if (kind == "consumed") await service.ExecuteAsync(selected, plan, null, default);
        var reads = backend.Reads;
        Assert.True((await service.ExecuteAsync(selected, plan, null, default)).WasRefused);
        Assert.Equal(reads, backend.Reads);
        Assert.Empty(backend.Commands);
    }

    [Theory, Trait("Category", "Safety")]
    [Trait("Category", "Windows")]
    [InlineData("steam.exe", @"C:\Steam\steam.exe", "-shutdown")]
    [InlineData("EpicGamesLauncher.exe", "taskkill.exe", "/IM EpicGamesLauncher.exe")]
    public async Task Graceful_shutdown_uses_catalogue_commands_without_force(string executable, string command, string arguments)
    {
        var runner = new RecordingRunner();
        var backend = new Virgil.Infrastructure.Windows.WindowsLauncherShutdownBackend(runner, (_, _) => (true, new[] { @"C:\Steam\steamapps\common" }), () => @"C:\Steam\steam.exe");
        if (executable == "steam.exe") await backend.ReadAsync("Steam", default);
        await backend.CloseAsync(executable, false, default);
        var request = Assert.Single(runner.Requests, r => r.FileName != "powershell.exe");
        Assert.Equal(command, request.FileName);
        Assert.Equal(arguments, string.Join(" ", request.Arguments));
        Assert.DoesNotContain("/F", request.Arguments);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.CloseAsync("notepad.exe", true, default));
        Assert.Equal(executable == "steam.exe" ? 2 : 1, runner.Requests.Count);
    }

    [Theory, Trait("Category", "Safety"), Trait("Category", "Windows")]
    [InlineData(null, false)]
    [InlineData(@"D:\Other\steam.exe", false)]
    [InlineData(@"C:\Steam\steam.exe", true)]
    public async Task Unverified_changed_or_forced_Steam_shutdown_never_runs(string? verified, bool force)
    {
        var runner = new RecordingRunner();
        var backend = new Virgil.Infrastructure.Windows.WindowsLauncherShutdownBackend(runner,
            (_, _) => (true, new[] { @"C:\Steam\steamapps\common" }), () => verified);
        await backend.ReadAsync("Steam", default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.CloseAsync("steam.exe", force, default));
        Assert.Equal("powershell.exe", Assert.Single(runner.Requests).FileName);
    }

    [Fact, Trait("Category", "Safety")]
    public void Process_protection_policy_still_refuses_launcher_close_outside_update_sequence()
        => new L6BehaviorTests().Tray_only_launcher_over_threshold_is_reported_without_close_action("steam");

    [Fact, Trait("Category", "Safety")]
    public void Launcher_shutdown_policy_has_only_sequence_and_composition_callers()
    {
        var source = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src");
        var references = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(file => File.ReadAllText(file).Contains("LauncherShutdownPolicy", StringComparison.Ordinal))
            .Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(new[] { "LauncherShutdownPolicy.cs", "ServiceCollectionExtensions.cs", "UpdateSequenceService.cs" }, references);
    }
    private sealed class RecordingRunner : Virgil.Core.Processes.IProcessRunner
    {
        private readonly object _requestsLock = new();
        private readonly List<Virgil.Core.Processes.ProcessRunRequest> _requests = [];
        public IReadOnlyList<Virgil.Core.Processes.ProcessRunRequest> Requests
        {
            get { lock (_requestsLock) return _requests.ToArray(); }
        }
        public bool MissingSystemPath { get; set; }
        public int SoftExitCode { get; set; }
        public Task<Virgil.Core.Processes.ProcessRunResult> RunAsync(Virgil.Core.Processes.ProcessRunRequest request, CancellationToken token)
        {
            lock (_requestsLock) _requests.Add(request);
            if (request.FileName == "powershell.exe")
            {
                var processes = new List<LauncherProcess> { new(1, 0, @"C:\Steam\steam.exe", "steam.exe"), new(2, 1, @"C:\Steam\bin\steamwebhelper.exe", "steamwebhelper.exe") };
                if (MissingSystemPath) processes.Add(new(99, 0, null!, "System"));
                return Task.FromResult(new Virgil.Core.Processes.ProcessRunResult(0, System.Text.Json.JsonSerializer.Serialize(processes), ""));
            }
            return Task.FromResult(new Virgil.Core.Processes.ProcessRunResult(request.Arguments.Contains("/F") ? 0 : SoftExitCode, "", ""));
        }
        public Task<Virgil.Core.Processes.ProcessLaunchResult> LaunchAsync(Virgil.Core.Processes.ProcessLaunchRequest request, CancellationToken token) => throw new InvalidOperationException();
    }

    [Theory, Trait("Category", "Safety")]
    [InlineData("Steam", "steamwebhelper.exe")]
    [InlineData("Steam", "steamservice.exe")]
    [InlineData("Epic Games", "EpicWebHelper.exe")]
    [InlineData("EA app", "EABackgroundService.exe")]
    [InlineData("Ubisoft Connect", "UplayWebCore.exe")]
    public async Task Known_launcher_helpers_allow_shutdown(string name, string helper)
    {
        var backend = new Backend { Snapshot = new(true,
            [new(1, 0, "C:/Launcher/" + LauncherCatalog.Executables[name]), new(2, 1, "C:/Launcher/" + helper)], ["C:/Games"]) };
        var clock = new Clock();
        var pending = Execute(backend, clock, name);
        Assert.Equal(new[] { false }, backend.Commands);
        await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(15));
        var result = await WaitForShutdownAsync(pending);
        Assert.Equal(new[] { false }, backend.Commands);
        Assert.Contains(result.Steps, step => step.VerifiedStatus == "non lancée");
    }

    [Theory, Trait("Category", "Safety")]
    [InlineData("unknown-descendant")]
    [InlineData("helper-in-library")]
    [InlineData("other-launcher-helper")]
    public async Task Helper_allowlist_does_not_hide_games_or_unknown_descendants(string kind)
    {
        var processes = new List<LauncherProcess> { new(1, 0, "C:/Steam/steam.exe"), new(2, 1, "C:/Steam/bin/steamwebhelper.exe") };
        processes.Add(kind switch
        {
            "helper-in-library" => new(3, 2, "C:/Steam/steamapps/common/Game/steamwebhelper.exe"),
            "other-launcher-helper" => new(3, 2, "C:/Other/EpicWebHelper.exe"),
            _ => new(3, 2, "", "unknown.exe")
        });
        var backend = new Backend { Snapshot = new(true, processes, ["C:/Steam/steamapps/common"]) };
        await Execute(backend, new Clock());
        Assert.Empty(backend.Commands);
    }

    [Fact, Trait("Category", "Safety"), Trait("Category", "Windows")]
    public Task Empty_system_path_outside_launcher_tree_does_not_block_shutdown() => VerifyNativeShutdown(true, 0);
    [Fact, Trait("Category", "Safety"), Trait("Category", "Windows")]
    public Task Failed_soft_shutdown_never_forces_after_15_seconds() => VerifyNativeShutdown(false, 1);
    private static async Task VerifyNativeShutdown(bool missingSystemPath, int softExitCode)
    {
        var runner = new RecordingRunner { MissingSystemPath = missingSystemPath, SoftExitCode = softExitCode };
        var backend = new Virgil.Infrastructure.Windows.WindowsLauncherShutdownBackend(runner, (_, _) => (true, new[] { @"C:\Steam\steamapps\common" }), () => @"C:\Steam\steam.exe");
        var clock = new Clock();
        var authority = new ConfirmationService(clock);
        var service = new UpdateSequenceService(new SequenceBackend(), authority, launcherShutdown: new(backend, clock));
        UpdateSequenceStep[] selected = [SteamStep];
        var pending = service.ExecuteAsync(selected, authority.Issue(service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null)), null, default);
        Assert.Equal(@"C:\Steam\steam.exe", Assert.Single(runner.Requests, r => r.Arguments.Contains("-shutdown")).FileName);
        var firstArming = await clock.AdvanceWhenArmedAsync(TimeSpan.FromSeconds(14));
        await clock.WaitForArmingAsync(firstArming);
        Assert.DoesNotContain(runner.Requests, r => r.Arguments.Contains("/F"));
        clock.Advance(TimeSpan.FromSeconds(1));
        var result = await WaitForShutdownAsync(pending);
        Assert.DoesNotContain(runner.Requests, r => r.Arguments.Contains("/F"));
        Assert.Contains(result.Steps, s => s.VerifiedStatus == "non lancée");
    }

    [Fact, Trait("Category", "Safety")]
    public async Task Launcher_exit_before_deadline_does_not_wait_for_force()
    {
        var backend = new Backend();
        var clock = new Clock();
        var pending = Execute(backend, clock);
        await clock.WaitForArmingAsync(previousGeneration: 0);
        backend.Snapshot = backend.Snapshot with { Processes = [] };
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForShutdownAsync(pending);
        Assert.Equal(new[] { false }, backend.Commands);
    }

    private static async Task<UpdateSequenceResult> WaitForShutdownAsync(Task<UpdateSequenceResult> pending)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { return await pending.WaitAsync(deadline.Token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !pending.IsCompleted)
        {
            Assert.Fail($"Fermeture attendue sous 10 s après l’avance de l’horloge. État de la tâche : {pending.Status}.");
            throw;
        }
    }

    private static Task<UpdateSequenceResult> Execute(Backend backend, Clock clock, string name = "Steam")
    {
        var authority = new ConfirmationService(clock);
        var service = new UpdateSequenceService(new SequenceBackend(), authority, launcherShutdown: new(backend, clock));
        UpdateSequenceStep[] selected = [name == "Steam" ? SteamStep :
            new(name, name, UpdateComponent.Launcher, new Virgil.Contracts.UpdateItem
            { Id = "Vendor.Client", Name = name, InstalledVersion = "1.0", AvailableVersion = "2.0", SourceName = "winget" }) { IsSingleItem = true }];
        return service.ExecuteAsync(selected, authority.Issue(service.CreatePreview(selected), new(ConfirmationLevel.Reinforced, null)), null, default);
    }
    private static readonly UpdateSequenceStep SteamStep = new("Steam", "Steam", UpdateComponent.Launcher)
    { SteamSession = new(true, @"C:\Steam\steam.exe") };
    private sealed class SequenceBackend : IUpdateSequenceBackend, ISteamUpdateBackend, ISteamClient
    {
        public ISteamClient SteamClient => this;
        public TimeSpan SteamWaitLimit => TimeSpan.Zero;
        public Task<SteamSession> ReadSessionAsync(CancellationToken token) => Task.FromResult(SteamStep.SteamSession!);
        public Task<IReadOnlyList<SteamGameState>> ReadGamesAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<SteamGameState>>([new("1", "Jeu", 4, "1")]);
        public Task<SteamExecutableCheck> CheckExecutableAsync(string? path, CancellationToken token) =>
            Task.FromResult(new SteamExecutableCheck(path == SteamStep.SteamSession!.ExecutablePath, ""));
        public Task<bool> LaunchSilentAsync(string path, CancellationToken token) => Task.FromResult(true);
        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token) => throw new InvalidOperationException();
    }
    private sealed class Backend : ILauncherShutdownBackend
    {
        public int Reads { get; private set; }
        public List<bool> Commands { get; } = [];
        public LauncherSnapshot Snapshot { get; set; } = new(true, [new(1, 0, "C:/Steam/steam.exe")], [@"C:\Steam\steamapps\common"]);
        public Task<LauncherSnapshot> ReadAsync(string launcherName, CancellationToken token) { Reads++; return Task.FromResult(Snapshot); }
        public Task CloseAsync(string executable, bool force, CancellationToken token) { Commands.Add(force); return Task.CompletedTask; }
    }
    private sealed class Clock : TimeProvider
    {
        private readonly object _timersLock = new();
        private TaskCompletionSource armed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long armingGeneration;
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        private long timestamp;
        public override long GetTimestamp() { lock (_timersLock) return timestamp; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        private readonly List<Timer> timers = [];
        public override DateTimeOffset GetUtcNow() { lock (_timersLock) return now; }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_timersLock)
            {
                var timer = new Timer(this, callback, state, now + dueTime);
                timers.Add(timer);
                SignalArming(dueTime);
                return timer;
            }
        }
        // Called under _timersLock when the delay registers or changes its timer.
        private void SignalArming(TimeSpan dueTime)
        {
            if (dueTime == Timeout.InfiniteTimeSpan) return;
            armingGeneration++;
            armed.SetResult();
            armed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public async Task<long> AdvanceWhenArmedAsync(TimeSpan span)
        {
            var generation = await WaitForArmingAsync(previousGeneration: 0);
            Advance(span);
            return generation;
        }

        public async Task<long> WaitForArmingAsync(long previousGeneration)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                Task changed;
                lock (_timersLock)
                {
                    if (armingGeneration > previousGeneration) return armingGeneration;
                    changed = armed.Task;
                }
                try { await changed.WaitAsync(deadline.Token); }
                catch (OperationCanceledException)
                {
                    lock (_timersLock)
                    {
                        if (armingGeneration > previousGeneration) return armingGeneration;
                        Assert.Fail($"Nouvel armement attendu sous 10 s après la génération {previousGeneration}. Génération observée : {armingGeneration}, horloge : {now:O}.");
                    }
                }
            }
        }

        public void Advance(TimeSpan span)
        {
            Timer[] snapshot;
            DateTimeOffset current;
            lock (_timersLock)
            {
                now += span;
                timestamp += span.Ticks;
                current = now;
                snapshot = timers.ToArray();
            }
            foreach (var timer in snapshot) timer.Fire(current);
        }
        private sealed class Timer(Clock clock, TimerCallback callback, object? state, DateTimeOffset due) : ITimer
        {
            private bool disposed;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (clock._timersLock)
                {
                    if (disposed) return false;
                    due = clock.now + dueTime;
                    clock.SignalArming(dueTime);
                    return true;
                }
            }
            public void Fire(DateTimeOffset now)
            {
                lock (clock._timersLock)
                {
                    if (disposed || now < due) return;
                    disposed = true;
                }
                callback(state);
            }
            public void Dispose() { lock (clock._timersLock) disposed = true; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
