using System.Reflection;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Virgil.Core.Interventions;
using Virgil.Infrastructure.Windows;
using Virgil.ElevatedHelper;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC22NettoyageSystemeTests
{
    [Fact]
    public void T1_ComponentCleanup()
    {
        var command = Command(InterventionId.CleanComponentStore);
        Assert.Equal("dism.exe", command.FileName);
        Assert.Equal(new[] { "/Online", "/Cleanup-Image", "/StartComponentCleanup" }, command.Arguments);
        Assert.True(command.NonInterruptible);
    }

    [Fact]
    public void T2_ResetBaseRemainsForbidden()
    {
        var method = typeof(ElevatedActionAllowlist).GetMethod("IsForbiddenArgument", BindingFlags.NonPublic | BindingFlags.Static)!;
        foreach (var value in new[] { "/ResetBase", "/resetbase" })
            Assert.True((bool)method.Invoke(null, [value])!);
        foreach (var value in new[] { "/StartComponentCleanup", "Delete-DeliveryOptimizationCache", "-Force" })
            Assert.False((bool)method.Invoke(null, [value])!);
        var allowlist = new ElevatedActionAllowlist();
        foreach (var id in Enum.GetValues<InterventionId>())
            if (allowlist.TryGet(id, "C:", out var spec))
                foreach (var command in spec.Commands)
                    Assert.DoesNotContain("/ResetBase", command.Arguments, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void T3_CacheCommands()
    {
        var delivery = Command(InterventionId.CleanDeliveryOptimizationCache);
        Assert.Equal("powershell.exe", delivery.FileName);
        Assert.Equal(new[] { "-NoProfile", "-NonInteractive", "-Command", "Delete-DeliveryOptimizationCache", "-Force" }, delivery.Arguments);
        Assert.True(delivery.NonInterruptible);
        var update = Command(InterventionId.CleanWindowsUpdateCache);
        Assert.Equal("virgil-wu-download-cleanup", update.FileName);
        Assert.Empty(update.Arguments);
        Assert.False(update.NonInterruptible);
    }

    private static ElevatedCommandSpec Command(InterventionId id)
    {
        Assert.True(new ElevatedActionAllowlist().TryGet(id, "C:", out var spec));
        Assert.False(spec.RebootRequiredOnSuccess);
        return Assert.Single(spec.Commands);
    }
    private const string RestartError = "Le service wuauserv n'a pas redémarré : redémarrez le PC pour que Windows le relance.";
    private const CleanupZoneId Wu = CleanupZoneId.WindowsUpdateCache;
    private const CleanupZoneId Do = CleanupZoneId.DeliveryOptimizationCache;
    private const CleanupZoneId Components = CleanupZoneId.WindowsComponentStore;
    private static readonly CancellationToken Token = CancellationToken.None;

    [Fact]
    public async Task T4_ServicesStopAndRestartInOrder()
    {
        var host = new Host();
        var result = await Run(host);
        Assert.Equal(new[] { "arrêt:wuauserv", "arrêt:bits", "suppression:a.bin", "suppression:b.bin",
            "suppression:c", "démarrage:bits", "démarrage:wuauserv" }, host.Operations);
        Assert.Equal(0, result.ExitCode);
        Assert.EndsWith("VIRGIL|cleanup|DONE|4|0|500", result.StandardOutput);
    }

    [Fact]
    public async Task T5_LockedFileDoesNotPreventCleanupOrRestart()
    {
        var host = new Host { Delete = name => { if (name == "b.bin") throw new IOException("verrouillé"); } };
        var result = await Run(host);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("VIRGIL|cleanup|ERROR|Suppression impossible : b.bin (verrouillé)", result.StandardOutput);
        Assert.Equal(new[] { "suppression:c", "démarrage:bits", "démarrage:wuauserv" }, host.Operations.TakeLast(3));
        Assert.EndsWith("VIRGIL|cleanup|DONE|3|1|400", result.StandardOutput);
    }

    [Fact]
    public async Task T6_StopTimeoutPreventsDeletion()
    {
        var host = new Host { Stop = name => name != "bits" };
        var result = await Run(host);
        Assert.Equal(new[] { "arrêt:wuauserv", "arrêt:bits", "démarrage:wuauserv" }, host.Operations);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("VIRGIL|cleanup|ERROR|Arrêt impossible du service bits : aucun fichier supprimé.", result.StandardOutput);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task T7_RestartFailureOverridesCancellationAndOtherServicesStillRestart(bool bitsThrows)
    {
        using var cancel = new CancellationTokenSource();
        var host = new Host { Delete = _ => cancel.Cancel(), Start = name => name == "bits"
            ? bitsThrows ? throw new InvalidOperationException() : true : bitsThrows };
        var result = await Run(host, cancel.Token);
        Assert.Equal(2, result.ExitCode);
        Assert.False(result.Cancelled);
        Assert.Contains("VIRGIL|cleanup|ERROR|" + (bitsThrows ? RestartError.Replace("wuauserv", "bits") : RestartError), result.StandardOutput);
        Assert.Equal(new[] { "démarrage:bits", "démarrage:wuauserv" }, host.Operations.TakeLast(2));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task T8_CancellationPriorToStopOrBetweenEntries(bool cancelBefore)
    {
        using var cancel = new CancellationTokenSource();
        if (cancelBefore) cancel.Cancel();
        var host = new Host { Delete = _ => cancel.Cancel() };
        var result = await Run(host, cancel.Token);
        Assert.Equal(-1, result.ExitCode);
        Assert.True(result.Cancelled);
        if (cancelBefore)
        {
            Assert.Empty(host.Operations);
            Assert.Contains("VIRGIL|cleanup|ERROR|Nettoyage annulé avant l'arrêt des services : aucun fichier supprimé.", result.StandardOutput);
        }
        else
        {
            Assert.Equal(new[] { "suppression:a.bin", "démarrage:bits", "démarrage:wuauserv" }, host.Operations.Skip(2));
            Assert.Contains("VIRGIL|cleanup|ERROR|Nettoyage annulé : 2 élément(s) non supprimé(s).", result.StandardOutput);
        }
    }

    [Fact]
    public async Task T9_RootLinksStoppedServicesAndErrorLimit()
    {
        var absent = new Host { Root = null };
        var noWork = await Run(absent);
        Assert.Equal(0, noWork.ExitCode);
        Assert.Contains("Dossier Download absent : rien à nettoyer.", noWork.StandardOutput);
        Assert.EndsWith("VIRGIL|cleanup|DONE|0|0|0", noWork.StandardOutput);
        Assert.Empty(absent.Operations);
        var link = new Host { Root = FileAttributes.Directory | FileAttributes.ReparsePoint };
        Assert.Equal(1, (await Run(link)).ExitCode);
        Assert.Empty(link.Operations);
        var stopped = new Host { Entries = ["lien"] };
        stopped.States["bits"] = WindowsUpdateServiceState.Stopped;
        Assert.Contains("VIRGIL|cleanup|ERROR|Élément ignoré (point de réanalyse) : lien", (await Run(stopped)).StandardOutput);
        Assert.Equal(new[] { "arrêt:wuauserv", "démarrage:wuauserv" }, stopped.Operations);
        var locked = new Host { Entries = Enumerable.Range(1, 25).Select(i => i.ToString()).ToArray(),
            Delete = _ => throw new IOException() };
        var output = (await Run(locked)).StandardOutput;
        Assert.Equal(20, output.Split('\n').Count(line => line.StartsWith("VIRGIL|cleanup|ERROR|Suppression impossible", StringComparison.Ordinal)));
        Assert.Contains("VIRGIL|cleanup|ERROR|… et 5 autre(s) élément(s) non supprimé(s).", output);
        Assert.EndsWith("VIRGIL|cleanup|DONE|0|25|0", output);
    }

    [Fact]
    public async Task T10_SelectionMeasuresSpaceAndDoesNotInventFileCounts()
    {
        var system = new SystemService(new(CleanupStepStatus.Completed, 10000, 15000, []));
        var step = Assert.Single((await Select(Execution(system), [Preview(Wu)])).Steps);
        Assert.Equal(new[] { Wu }, system.Calls);
        Assert.Equal(CleanupStepStatus.Completed, step.Status);
        Assert.Equal(0, step.DeletedFiles);
        Assert.Equal(5000, step.DeletedBytes);
        Assert.Equal(0, step.ErrorFiles);
        Assert.Equal($"Espace libéré : {ScanRules.FormatBytes(5000)} (espace libre avant : {ScanRules.FormatBytes(10000)}, après : {ScanRules.FormatBytes(15000)}).", step.SpaceSummary);
    }

    [Theory, InlineData(null, 50L), InlineData(100L, 50L)]
    public async Task T11_FailedServiceAndMissingOrNegativeMeasurement(long? before, long after)
    {
        var preview = Preview(Wu);
        var system = new SystemService(new(CleanupStepStatus.Failed, before, after, [RestartError]));
        var step = await Execution(system).ExecuteZoneAsync(preview, TestPlans.Cleanup(preview), null, Token);
        Assert.Equal(new[] { Wu }, system.Calls);
        Assert.Equal(CleanupStepStatus.Failed, step.Status);
        Assert.Equal(1, step.ErrorFiles);
        Assert.Equal(new[] { RestartError }, step.Errors);
        Assert.Equal(0, step.DeletedBytes);
        if (before is null)
            Assert.Equal("Espace libéré non mesuré : espace libre du disque système indisponible.", step.SpaceSummary);
        var unavailable = Assert.Single((await Select(Execution(), [preview])).Steps);
        Assert.Equal(CleanupStepStatus.Failed, unavailable.Status);
        Assert.Equal(new[] { "Nettoyage Windows indisponible : service système non configuré." }, unavailable.Errors);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task T12_MixedSelectionCancellationAndExpiry(bool cancelBeforeWu)
    {
        using var cancel = new CancellationTokenSource();
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var zone = Definition(CleanupZoneId.UserTemporaryFiles) with { RootPath = root.FullName };
            var file = Path.Combine(root.FullName, "a.tmp");
            File.WriteAllText(file, "cache");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));
            var temporary = Assert.Single(await new CleanupPreviewService([zone]).PreviewAsync(null, Token));
            var system = new SystemService(new(CleanupStepStatus.Completed, 100, 150, []));
            var progress = new ProgressCallback(() => { if (cancelBeforeWu) cancel.Cancel(); });
            var executor = Execution(system);
            var selection = await Select(executor, [temporary, Preview(Wu)], cancel.Token, progress);
            Assert.False(File.Exists(file));
            Assert.Equal(cancelBeforeWu ? CleanupStepStatus.Cancelled : CleanupStepStatus.Completed, selection.Steps[1].Status);
            Assert.Equal(cancelBeforeWu ? Array.Empty<CleanupZoneId>() : new[] { Wu }, system.Calls);
            system.Calls.Clear();
            var expired = await Select(executor, [Preview(Wu) with { GeneratedAt = DateTimeOffset.UtcNow.AddMinutes(-11) }]);
            Assert.Equal("Sélection absente, non exécutable ou expirée.", expired.RefusalReason);
            Assert.Empty(system.Calls);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task T13_PreviewCountsBytesWithoutExposingCandidates()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = root.CreateSubdirectory("cache");
            File.WriteAllBytes(Path.Combine(root.FullName, "a"), new byte[3]);
            File.WriteAllBytes(Path.Combine(folder.FullName, "b"), new byte[4]);
            var preview = await Scan(Wu, root.FullName);
            Assert.Equal((2, 7L), (preview.EligibleFileCount, preview.EligibleBytes));
            Assert.Empty(preview.Candidates);
            Assert.Empty(preview.Errors);
            var empty = root.CreateSubdirectory("empty");
            Assert.Equal(0, (await Scan(Wu, empty.FullName)).EligibleFileCount);
            var missing = Path.Combine(root.FullName, "missing");
            var absent = await Scan(Wu, missing);
            Assert.Equal(0, absent.EligibleFileCount);
            Assert.Empty(absent.Errors);
            var components = await Scan(Components, missing);
            Assert.Equal((1, 0L), (components.EligibleFileCount, components.EligibleBytes));
            Assert.Empty(components.Errors);
            Assert.Empty(components.Candidates);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void T14_SystemRowsHaveExplicitSelection()
    {
        var previews = new[] { Preview(Wu), Preview(Do), Preview(Components) };
        Assert.All(previews, p =>
        {
            Assert.True(CleanupSelectionPolicy.CanSelect(p));
            Assert.True(CleanupSelectionPolicy.IsIncludedInSelectAll(p));
            Assert.False(CleanupSelectionPolicy.IsSelectedByDefault(p));
            Assert.Null(CleanupSelectionPolicy.IneligibleReason(p));
        });
        var old = Preview(CleanupZoneId.WindowsOld);
        Assert.False(CleanupSelectionPolicy.CanSelect(old));
        Assert.False(CleanupSelectionPolicy.IsIncludedInSelectAll(old));
        Assert.Equal("Windows.old : information seulement, suppression non proposée.", CleanupSelectionPolicy.IneligibleReason(old));
        Assert.False(CleanupSelectionPolicy.DefaultDecisions[Components]);
        Assert.Equal(CleanupNature.System, CleanupItemNature.For(Components));
        Assert.Equal("Aucun fichier système ni personnel n'est concerné.", CleanupConfirmationSummary.Create(previews));
    }

    [Theory]
    [InlineData(Wu, "Cache Windows Update", "Fichiers de mises à jour déjà téléchargés par Windows Update. Virgil arrête Windows Update et BITS, vide le dossier Download, puis les relance.")]
    [InlineData(Do, "Cache Delivery Optimization", "Cache de distribution des mises à jour Windows. L'outil officiel de Windows permet de le vider.")]
    [InlineData(Components, "Anciennes mises à jour Windows (composants)", "Anciennes versions de composants remplacées par des mises à jour, nettoyées par l'outil officiel de Windows (DISM). Les mises à jour installées restent désinstallables.")]
    public void T15_CatalogActivatesOnlySystemZones(CleanupZoneId id, string title, string description)
    {
        var zone = Definition(id);
        Assert.True(zone.IsExecutable);
        Assert.True(zone.RequiresElevation);
        Assert.True(zone.RequiresReinforcedConfirmation);
        Assert.Equal(CleanupClassification.AdvancedCleanable, zone.Classification);
        Assert.Equal(TimeSpan.Zero, zone.MinimumAge);
        Assert.Equal(title, zone.DisplayName);
        Assert.Equal(description, zone.Description);
        Assert.False(Definition(CleanupZoneId.WindowsOld).IsExecutable);
        Assert.False(Definition(CleanupZoneId.MicrosoftStoreCache).IsExecutable);
        Assert.Equal(new[] { Wu, Do, CleanupZoneId.WindowsOld, Components }, Enum.GetValues<CleanupZoneId>().Where(SystemCleanupZones.Handles));
    }

    [Theory]
    [InlineData(Wu, InterventionId.CleanWindowsUpdateCache, InterventionStatus.Completed, 0, "VIRGIL|cleanup|DONE|3|0", CleanupStepStatus.Completed, null)]
    [InlineData(Wu, InterventionId.CleanWindowsUpdateCache, InterventionStatus.PartialFailure, 2, "VIRGIL|cleanup|ERROR|" + RestartError, CleanupStepStatus.Failed, RestartError)]
    [InlineData(Do, InterventionId.CleanDeliveryOptimizationCache, InterventionStatus.PartialFailure, 1, "", CleanupStepStatus.PartialFailure, "Échec du vidage du cache Delivery Optimization : l'outil Windows a renvoyé le code 1.")]
    [InlineData(Components, InterventionId.CleanComponentStore, InterventionStatus.Cancelled, -1, "", CleanupStepStatus.Cancelled, "Nettoyage annulé.")]
    [InlineData(Wu, InterventionId.CleanWindowsUpdateCache, InterventionStatus.Failed, -1, "", CleanupStepStatus.Failed, "Droits administrateur requis.")]
    public async Task T16_ElevatedStatusAndMeasurements(CleanupZoneId zone, InterventionId id, InterventionStatus status,
        int code, string output, CleanupStepStatus expected, string? error)
    {
        var client = new Client(() => new() { Status = status, ExitCode = code, SummaryOutput = output, ReadableError = "Droits administrateur requis." });
        var space = new Queue<long>([100, 160]);
        var service = new WindowsSystemCleanupService(client, () => space.Dequeue());
        var result = await service.RunAsync(zone, Token);
        Assert.Equal((expected, (long?)100, (long?)160), (result.Status, result.FreeBytesBefore, result.FreeBytesAfter));
        Assert.Equal(error is null ? [] : new[] { error }, result.Errors);
        Assert.Equal(id, client.Received!.Id);
        Assert.True(client.Received.RequiresAdministrator);
    }

    [Fact]
    public async Task T16_ErrorsAndUnknownZone()
    {
        var service = new WindowsSystemCleanupService(new Client(() => throw new InvalidOperationException("x")), () => 100);
        var result = await service.RunAsync(Wu, Token);
        Assert.Equal(CleanupStepStatus.Failed, result.Status);
        Assert.Equal(new[] { "Nettoyage Windows impossible : x" }, result.Errors);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.RunAsync(CleanupZoneId.UserTemporaryFiles, Token));
    }

    [Fact]
    public void T17_PersonalPolicyPreservesSyntheticEstimatesAndStillProtectsPersonalFiles()
    {
        var policy = new PersonalFolderPolicy(new Folders([]));
        foreach (var id in new[] { Wu, Do, Components })
        {
            var row = policy.Apply(Preview(id) with { ExaminedFileCount = 2, EligibleFileCount = 2, EligibleBytes = 7 });
            Assert.Equal((2, 7L, false), (row.EligibleFileCount, row.EligibleBytes, row.Definition.IsPersonalFolder));
            Assert.True(CleanupSelectionPolicy.CanSelect(row));
        }
        var recycle = policy.Apply(Preview(CleanupZoneId.RecycleBin) with { ExaminedFileCount = 3, EligibleFileCount = 3, EligibleBytes = 1024 });
        Assert.Equal((3, 1024L), (recycle.EligibleFileCount, recycle.EligibleBytes));
        var root = Path.Combine(Path.GetTempPath(), "c22-personnel");
        var candidate = new CleanupCandidate(CleanupZoneId.UserTemporaryFiles, Path.Combine(root, "a.tmp"), "a.tmp", 5,
            DateTimeOffset.UtcNow, true, null);
        var ordinary = Preview(CleanupZoneId.UserTemporaryFiles) with { Candidates = [candidate] };
        var unchanged = policy.Apply(ordinary);
        Assert.Equal((1, 5L), (unchanged.EligibleFileCount, unchanged.EligibleBytes));
        Assert.Equal(0, new PersonalFolderPolicy(new Folders([new(KnownFolder.Documents, root)])).Apply(ordinary).EligibleFileCount);
    }

    private static CleanupZoneDefinition Definition(CleanupZoneId id) => CleanupZoneCatalog.CreateDefault().Single(zone => zone.Id == id);
    private static CleanupZonePreview Preview(CleanupZoneId id) => new(Definition(id), DateTimeOffset.UtcNow, 1, 1, 0, 0, [], []);
    private static async Task<CleanupZonePreview> Scan(CleanupZoneId id, string root) =>
        Assert.Single(await new CleanupPreviewService([Definition(id) with { RootPath = root }]).PreviewAsync(null, Token));
    private static CleanupExecutionService Execution(ISystemCleanupService? system = null) =>
        new(new CleanupDisk(), TestPlans.Authority, systemCleanup: system);
    private static Task<CleanupSelectionResult> Select(CleanupExecutionService executor, CleanupZonePreview[] rows,
        CancellationToken token = default, IProgress<CleanupProgress>? progress = null)
    {
        var preview = CleanupSelectionAction.CreatePreview(rows);
        var plan = TestPlans.Authority.Issue(preview, new(RiskConfirmationPolicy.RequiredLevel(preview.RiskLevel), null));
        return executor.ExecuteSelectionAsync(rows, plan, progress, token);
    }

    private static Task<ElevatedCommandResult> Run(Host host, CancellationToken token = default) =>
        new SystemCleanupRunner(host, new FakeTimeProvider(), Path.Combine(Path.GetTempPath(), "Windows", "System32")).RunAsync(token);

    private sealed class Host : ISystemCleanupHost
    {
        public List<string> Operations { get; } = [];
        public Dictionary<string, WindowsUpdateServiceState> States { get; } = new()
        { ["TrustedInstaller"] = WindowsUpdateServiceState.Stopped, ["wuauserv"] = WindowsUpdateServiceState.Running, ["bits"] = WindowsUpdateServiceState.Running };
        public bool RebootPending { get; init; }
        public bool IsRebootPending() => RebootPending;
        public FileAttributes? Root { get; init; } = FileAttributes.Directory;
        public string[] Entries { get; init; } = ["a.bin", "b.bin", "c"];
        public Func<string, bool> Stop { get; init; } = _ => true;
        public Func<string, bool> Start { get; init; } = _ => true;
        public Action<string>? Delete { get; init; }

        public WindowsUpdateServiceInfo InspectService(string name) => new(States[name], false);
        public WindowsUpdateServiceState ReadServiceState(string name) => States[name];
        public void RequestStop(string name) { Operations.Add("arrêt:" + name); if (Stop(name)) States[name] = WindowsUpdateServiceState.Stopped; }
        public void RequestStart(string name) { Operations.Add("démarrage:" + name); if (Start(name)) States[name] = WindowsUpdateServiceState.Running; }
        public FileAttributes? ReadAttributes(string path) => Path.GetFileName(path) switch
        { "Download" => Root, "lien" => FileAttributes.ReparsePoint, "c" => FileAttributes.Directory, _ => FileAttributes.Normal };
        public IReadOnlyList<string> EnumerateEntries(string directory) => Entries.Select(name => Path.Combine(directory, name)).ToArray();
        public (int Files, long Bytes) DeleteEntry(string path) { var name = Path.GetFileName(path); Operations.Add("suppression:" + name); Delete?.Invoke(name); return name == "c" ? (2, 300) : (1, 100); }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _timestamp;
        public override long GetTimestamp() => _timestamp += 31 * TimestampFrequency;
    }

    private sealed class SystemService(SystemCleanupResult result) : ISystemCleanupService
    {
        public List<CleanupZoneId> Calls { get; } = [];
        public Task<SystemCleanupResult> RunAsync(CleanupZoneId zone, CancellationToken cancellationToken)
        { Calls.Add(zone); return Task.FromResult(result); }
    }

    private sealed class ProgressCallback(Action run) : IProgress<CleanupProgress>
    {
        public void Report(CleanupProgress value) { if (value.Percent == 100) run(); }
    }

    private sealed class Client(Func<ElevatedInterventionResult> execute) : IInterventionElevatedHelperClient
    {
        public InterventionDefinition? Received { get; private set; }
        public Task<ElevatedInterventionResult> ExecuteAsync(InterventionDefinition definition, CancellationToken cancellationToken)
        { Received = definition; return Task.FromResult(execute()); }
    }

    private sealed class Folders(IReadOnlyList<KnownFolderPath> folders) : IKnownFoldersProvider
    { public IReadOnlyList<KnownFolderPath> GetFolders() => folders; }
}
