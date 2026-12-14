using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Virgil.Core.Interventions;
using Virgil.Core.Updates;
using Virgil.ElevatedHelper;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC17CoreTests
{
    private const string ProtectedName = "Nom personnel ou sensible détecté : fichier conservé par les gardes existantes.";
    private const string RestoreFailure = "Non installée : point de restauration non vérifié.";
    private const string PreparationFailure = "Non installée : préparation administrateur non vérifiée (autorisation refusée ou assistant sans résultat).";
    private const string Session = "f813d575-a123-4788-b34a-d547c15c5663";

    [Fact]
    public void Scan_marks_files_the_executor_would_refuse_as_ineligible()
    {
        var preview = Scan(@"Network\Cookies", @"Service Worker\CacheStorage\a.bin", "app.log");
        Assert.Collection(preview.Candidates,
            candidate => AssertGuarded(candidate),
            candidate => AssertGuarded(candidate),
            candidate => Assert.True(candidate.IsEligible));
        Assert.Equal(1, preview.EligibleFileCount);
        Assert.Equal(10, preview.EligibleBytes);
    }

    [Fact]
    public void Scan_and_executor_agree_on_every_eligible_remnant_file()
    {
        var previews = new[]
        {
            Scan(@"Network\Cookies", @"Service Worker\CacheStorage\a.bin", "app.log"),
            Scan(@"logs\app.log", @"cache\blob.bin", @"backups\old.dat", @"photos\thumb.dat",
                @"temp\trace.log", "picture.jpg", @"framework\a.dll", @"images\index", @"sessions\a.dat",
                "notes.txt", "payload.zip", @"data\state", @"games\progress", @"documents\catalog",
                @"jeux\asset", @"projects\state", @"work\cache", "table.xlsx", @"state\db.bin", @"temp\x.tmp")
        };
        var classifier = new CleanupSafetyClassifier();
        foreach (var preview in previews)
        {
            var eligible = preview.Candidates.Where(candidate => candidate.IsEligible).ToArray();
            Assert.NotEmpty(eligible);
            WithFiles(preview, onDisk =>
                Assert.All(onDisk.Candidates.Where(candidate => candidate.IsEligible), candidate =>
                    Assert.True(classifier.CanDeleteCandidate(onDisk.Definition, candidate.FullPath, out var reason), reason)));
        }
    }

    [Fact]
    public void Remnant_with_only_guarded_files_is_not_selectable()
    {
        var preview = Scan(@"Network\Cookies", @"Service Worker\CacheStorage\a.bin");
        Assert.False(CleanupSelectionPolicy.CanSelect(preview));
        Assert.Equal(0, preview.EligibleBytes);
        Assert.All(preview.Candidates, AssertGuarded);
    }

    [Theory]
    [InlineData("network")]
    [InlineData("framework")]
    [InlineData("photos")]
    [InlineData("jeux")]
    [InlineData("cache")]
    [InlineData("logs")]
    public void HasProtectedNameSegment_matches_CanDeleteCandidate_name_rule(string folder)
    {
        var relative = Path.Combine(folder, "file.bin");
        var preview = Scan(relative);
        WithFiles(preview, onDisk =>
        {
            var candidate = Assert.Single(onDisk.Candidates);
            var executorAllows = new CleanupSafetyClassifier().CanDeleteCandidate(onDisk.Definition, candidate.FullPath, out var reason);
            if (!executorAllows)
                Assert.Equal("Nom personnel ou sensible détecté.", reason);
            var method = typeof(CleanupSafetyClassifier).GetMethod("HasProtectedNameSegment");
            Assert.NotNull(method);
            Assert.Equal(!executorAllows, Assert.IsType<bool>(method.Invoke(null, [relative])));
        });
    }

    private static void WithFiles(CleanupZonePreview preview, Action<CleanupZonePreview> assertion)
    {
        var temporary = Directory.CreateTempSubdirectory("Virgil-C17-");
        try
        {
            var root = Path.Combine(temporary.FullName, "ExampleApp");
            var candidates = preview.Candidates.Select(candidate =>
            {
                var path = Path.Combine(root, Path.GetRelativePath(preview.Definition.RootPath, candidate.FullPath));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "cache");
                return candidate with { FullPath = path };
            }).ToArray();
            assertion(preview with
            {
                Definition = preview.Definition with
                {
                    RootPath = root, ValidatedRemnantRoot = root, RemnantAllowedRoot = temporary.FullName
                },
                Candidates = candidates
            });
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private static void AssertGuarded(CleanupCandidate candidate)
    {
        Assert.False(candidate.IsEligible);
        Assert.Equal(ProtectedName, candidate.ExclusionReason);
    }

    private static CleanupZonePreview Scan(params string[] relativePaths)
    {
        var now = DateTimeOffset.UtcNow;
        var allowed = Path.GetFullPath("C17");
        var root = Path.Combine(allowed, "ExampleApp");
        var files = relativePaths.Select(relative =>
            new FootprintFile(Path.Combine(root, relative.Replace('\\', Path.DirectorySeparatorChar)), 10, now)).ToArray();
        return Assert.Single(new LeftoverAnalyzer().Analyze(new([], [],
            [new("ExampleApp", root, allowed, files, [], now)]), now));
    }

    [Fact]
    public async Task Prepare_with_failed_restore_runs_defender_and_registration_but_never_reports_ok()
    {
        var commands = new Commands();
        var agent = new Agent();
        var result = await UpdateMaintenanceRunner.ExecuteAsync(new()
        {
            ActionId = InterventionId.PrepareMicrosoftUpdates,
            UpdateIdentity = "defender,microsoft-update",
            RestoreSessionId = Session
        }, commands, agent);

        Assert.False(result.Success);
        Assert.Contains("VIRGIL|restore-point|FAILED|", result.Message);
        Assert.DoesNotContain("VIRGIL|restore-point|OK|", result.Message);
        Assert.Contains("VIRGIL|defender|OK|", result.Message);
        Assert.Contains("VIRGIL|microsoft-update|OK|", result.Message);
        Assert.Single(commands.Calls, command => command.Arguments.Last() == "Update-MpSignature -ErrorAction Stop");
        Assert.Single(agent.Registrations);
        Assert.Empty(agent.Searches);
        Assert.Equal(0, agent.Installations);
    }

    [Fact]
    public async Task Install_microsoft_updates_still_refuses_without_verified_sequence()
    {
        var commands = new Commands();
        var agent = new Agent();
        var result = await UpdateMaintenanceRunner.ExecuteAsync(new()
        {
            ActionId = InterventionId.InstallMicrosoftUpdates,
            UpdateIdentity = "software",
            RestoreSessionId = Session
        }, commands, agent);

        Assert.False(result.Success);
        Assert.Empty(commands.Calls);
        Assert.Empty(agent.Searches);
        Assert.Equal(0, agent.Installations);
    }

    [Fact]
    public async Task Unverified_restore_blocks_only_windows_drivers_and_feature_upgrade()
    {
        var backend = new Backend(restoreVerified: false);
        var store = Assert.Single(await backend.StoreUpdates.ScanAsync([], default));
        var result = await Run(backend, Step(UpdateComponent.Defender), store, Step(UpdateComponent.Windows),
            Step(UpdateComponent.Driver), Step(UpdateComponent.WindowsFeatureUpgrade));

        Assert.True(Outcome(result, UpdateComponent.Defender).Succeeded);
        Assert.True(Outcome(result, UpdateComponent.Store).Succeeded);
        Assert.Equal(1, backend.Store.Starts);
        Assert.Equal(UpdateComponent.Defender, Assert.Single(backend.Executions));
        foreach (var component in new[] { UpdateComponent.Windows, UpdateComponent.Driver, UpdateComponent.WindowsFeatureUpgrade })
            AssertBlocked(Outcome(result, component), RestoreFailure);
    }

    [Fact]
    public async Task Ordinary_defender_failure_blocks_nothing()
    {
        var backend = new Backend(restoreVerified: true, defenderSucceeds: false);
        var result = await Run(backend, Step(UpdateComponent.Defender), Step(UpdateComponent.Windows));
        Assert.False(Outcome(result, UpdateComponent.Defender).Succeeded);
        Assert.True(Outcome(result, UpdateComponent.Windows).Succeeded);
        Assert.Equal(new[] { UpdateComponent.Defender, UpdateComponent.Windows }, backend.Executions);
    }

    [Fact]
    public async Task Refused_elevation_reports_preparation_not_restore_point()
    {
        var result = await Run(new Backend(restoreVerified: null), Step(UpdateComponent.Defender), Step(UpdateComponent.Windows));
        AssertBlocked(Outcome(result, UpdateComponent.Windows), PreparationFailure);
    }

    [Fact, Trait("Category", "Windows")]
    public async Task Helper_without_result_reports_preparation_not_restore_point()
    {
        var directory = Directory.CreateTempSubdirectory("Virgil-C17-");
        try
        {
            var store = new ElevatedHelperRequestStore(() => directory.FullName, new ElevatedProtocolRoot(),
                new ElevatedProtocolFiles(), () => Guid.NewGuid().ToByteArray(), () => DateTimeOffset.UtcNow);
            var launcher = new SilentLauncher();
            var storeClient = new StoreClient();
            var backend = new WindowsUpdateSequenceBackend(new TestRunner(), store, launcher, () => "helper", storeClient: storeClient);
            var storeStep = Assert.Single(await backend.StoreUpdates.ScanAsync([], default));
            var result = await Run(backend, Step(UpdateComponent.Defender), Step(UpdateComponent.MicrosoftUpdate), storeStep,
                Step(UpdateComponent.Windows), Step(UpdateComponent.Driver), Step(UpdateComponent.WindowsFeatureUpgrade));

            var restore = Outcome(result, UpdateComponent.Restore);
            Assert.Null(restore.RestorePointVerified);
            Assert.True(restore.SafetyBlocked);
            Assert.Equal(1, launcher.Calls);
            Assert.Equal(1, storeClient.Starts);
            Assert.True(Outcome(result, UpdateComponent.Store).Succeeded);
            Assert.Null(Outcome(result, UpdateComponent.Defender).SafetyBlocked);
            Assert.Null(Outcome(result, UpdateComponent.MicrosoftUpdate).SafetyBlocked);
            foreach (var component in new[] { UpdateComponent.Windows, UpdateComponent.Driver, UpdateComponent.WindowsFeatureUpgrade })
                AssertBlocked(Outcome(result, component), PreparationFailure);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static UpdateSequenceStep Step(UpdateComponent component) => new(component.ToString(), component.ToString(), component);

    private static Task<UpdateSequenceResult> Run(IUpdateSequenceBackend backend, params UpdateSequenceStep[] steps)
    {
        var confirmation = new ConfirmationService(TimeProvider.System);
        var service = new UpdateSequenceService(backend, confirmation);
        var plan = confirmation.Issue(service.CreatePreview(steps), new(ConfirmationLevel.Reinforced, null));
        return service.ExecuteAsync(steps, plan, null, default);
    }

    private static UpdateSequenceStepResult Outcome(UpdateSequenceResult result, UpdateComponent component) =>
        Assert.Single(result.Steps, step => step.Step.Component == component);

    private static void AssertBlocked(UpdateSequenceStepResult outcome, string message)
    {
        Assert.False(outcome.Succeeded);
        Assert.True(outcome.SafetyBlocked);
        Assert.Equal(message, outcome.Message);
    }

    private sealed class Commands : IElevatedCommandRunner
    {
        private readonly Queue<string> _reads = new(["[]", "[]"]);
        public List<ElevatedCommandSpec> Calls { get; } = [];

        public Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec command)
        {
            Calls.Add(command);
            var script = command.Arguments.Last();
            if (script.Contains("Get-ComputerRestorePoint", StringComparison.Ordinal))
                return Task.FromResult(new ElevatedCommandResult(0, _reads.Dequeue(), ""));
            if (script.Contains("Checkpoint-Computer", StringComparison.Ordinal))
                return Task.FromResult(new ElevatedCommandResult(1, "", "Protection indisponible"));
            return Task.FromResult(new ElevatedCommandResult(0, "", ""));
        }
    }

    private sealed class Agent : IWindowsUpdateAgent
    {
        public List<string> Registrations { get; } = [];
        public List<string> Searches { get; } = [];
        public int Installations { get; private set; }

        public bool IsServiceRegistered(string serviceId) => Registrations.Contains(serviceId);
        public void AddService(string serviceId, int flags) => Registrations.Add(serviceId);
        public Task<IReadOnlyList<IWindowsUpdateItem>> SearchAsync(string criteria, int serverSelection, string? serviceId)
        {
            Searches.Add(criteria);
            return Task.FromResult<IReadOnlyList<IWindowsUpdateItem>>([]);
        }
        public Task DownloadAsync(IReadOnlyList<IWindowsUpdateItem> updates) => Task.CompletedTask;
        public Task<WindowsUpdateInstallResult> InstallAsync(IReadOnlyList<IWindowsUpdateItem> updates)
        {
            Installations++;
            return Task.FromResult(new WindowsUpdateInstallResult(0, false, false));
        }
    }

    private sealed class Backend(bool? restoreVerified, bool defenderSucceeds = true) : IUpdateSequenceBackend, IStoreUpdateBackend
    {
        public StoreClient Store { get; } = new();
        public StoreUpdateService StoreUpdates => _store ??= new(Store);
        private StoreUpdateService? _store;
        public List<UpdateComponent> Executions { get; } = [];

        public async Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(IReadOnlyList<UpdateSequenceStep> steps, CancellationToken token)
        {
            var results = new List<UpdateSequenceStepResult>();
            if (steps.All(step => step.Component == UpdateComponent.Defender))
            {
                if (restoreVerified is null) throw new InvalidOperationException("Élévation refusée.");
                results.Add(new(Step(UpdateComponent.Restore), restoreVerified.Value, false, "Restauration")
                    { RestorePointVerified = restoreVerified });
            }
            foreach (var step in steps)
                results.Add(await ExecuteAsync(step, token));
            return results;
        }

        public Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken token)
        {
            Executions.Add(step.Component);
            return Task.FromResult(new UpdateSequenceStepResult(step,
                step.Component != UpdateComponent.Defender || defenderSucceeds, false, step.Title));
        }
    }

    private sealed class StoreClient : IStoreUpdateClient
    {
        public int Starts { get; private set; }
        public Task<StoreSearch> SearchAsync(CancellationToken token) =>
            Task.FromResult(new StoreSearch(true, "", [new("product", "family", "Application Store", "1.0")]));
        public Task<IReadOnlyDictionary<string, string>> ReadVersionsAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["family"] = Starts == 0 ? "1.0" : "2.0" });
        public Task<StoreStart> StartAsync(StorePackage package, CancellationToken token)
        {
            Starts++;
            return Task.FromResult(new StoreStart(true, ""));
        }
    }

    private sealed class TestRunner : Virgil.Core.Processes.IProcessRunner
    {
        public Task<Virgil.Core.Processes.ProcessRunResult> RunAsync(Virgil.Core.Processes.ProcessRunRequest request, CancellationToken token) =>
            Task.FromResult(new Virgil.Core.Processes.ProcessRunResult(0, request.Arguments.Last().Contains("Win32_Process") ? "\"ok\"" : "VIRGIL_CURRENT", ""));

        public Task<Virgil.Core.Processes.ProcessLaunchResult> LaunchAsync(Virgil.Core.Processes.ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Lancement inattendu.");
    }

    private sealed class SilentLauncher : IElevatedProcessLauncher
    {
        public int Calls { get; private set; }
        public Task<int> RunElevatedAsync(string executable, string requestPath, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(0);
        }
    }
}
