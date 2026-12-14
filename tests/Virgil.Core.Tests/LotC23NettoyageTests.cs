using Virgil.Core.Reports;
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

public sealed class LotC23NettoyageTests
{
    private const CleanupZoneId Wu = CleanupZoneId.WindowsUpdateCache;
    private const CleanupZoneId Do = CleanupZoneId.DeliveryOptimizationCache;
    private const CleanupZoneId Components = CleanupZoneId.WindowsComponentStore;
    private static readonly CancellationToken Token = CancellationToken.None;

    [Fact]
    public async Task T1_ServicesStopAndRestartInOrder()
    {
        var host = new Host();
        var result = await Run(host);
        Assert.Equal(new[] { "arrêt:wuauserv", "arrêt:bits", "suppression:a.bin", "suppression:b.bin",
            "suppression:c", "démarrage:bits", "démarrage:wuauserv" }, host.Operations);
        Assert.Equal(0, result.ExitCode);
        Assert.EndsWith("VIRGIL|cleanup|DONE|4|0|500", result.StandardOutput);
    }

    private const CleanupZoneId Old = CleanupZoneId.WindowsOld;
    private const string Prefix = "Nettoyage du cache Windows Update non lancé : ";
    private const string Suffix = ". Aucun fichier supprimé.";
    private const string Hint = "Windows.old : utilisez Paramètres > Système > Stockage > Fichiers temporaires, case « Installation(s) précédente(s) de Windows ».";
    private static string F(long bytes) => ScanRules.FormatBytes(bytes);

    private static async Task Refused(Host host, string reason)
    {
        var result = await Run(host);
        Assert.Equal(3, result.ExitCode);
        Assert.False(result.Cancelled);
        Assert.Contains("VIRGIL|cleanup|ERROR|" + Prefix + reason + Suffix, result.StandardOutput.Split('\n'));
        Assert.EndsWith("VIRGIL|cleanup|DONE|0|0|0", result.StandardOutput);
        Assert.Empty(host.Operations);
        Assert.Equal(0, host.Inspections);
    }

    [Theory]
    [InlineData(nameof(WindowsUpdateServiceState.Running), "en cours d’exécution")]
    [InlineData(nameof(WindowsUpdateServiceState.StartPending), "en cours de démarrage")]
    public Task T2_InstallerBusy(string state, string description)
    {
        var host = new Host();
        host.States["TrustedInstaller"] = Enum.Parse<WindowsUpdateServiceState>(state);
        return Refused(host, $"le service TrustedInstaller est {description}, une installation est probablement en cours. Réessayez plus tard");
    }

    [Fact]
    public Task T3_PendingRestart() => Refused(new Host { RebootPending = true }, "redémarrez d’abord le PC");

    [Fact]
    public Task T4_UnknownState() => Refused(new Host { Missing = true }, "service introuvable");

    [Fact]
    public async Task T5_NoRoot()
    {
        var host = new Host { Root = null };
        host.States["TrustedInstaller"] = WindowsUpdateServiceState.Running;
        var result = await Run(host);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Dossier Download absent : rien à nettoyer.", result.StandardOutput);
        Assert.EndsWith("VIRGIL|cleanup|DONE|0|0|0", result.StandardOutput);
        Assert.Equal(0, host.Reads);
        Assert.Empty(host.Operations);
    }

    [Fact, Trait("Category", "Windows")]
    public void T6_CountFilesBeforeDeletion()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var directory = root.CreateSubdirectory(@"Windows\System32");
            var host = new SystemCleanupHost();
            var file = Path.Combine(directory.FullName, "a.bin");
            File.WriteAllBytes(file, new byte[3]);
            Assert.Equal((1, 3L), host.DeleteEntry(file));
            Assert.False(File.Exists(file));
            var folder = directory.CreateSubdirectory("c");
            var nested = folder.CreateSubdirectory("nested");
            foreach (var size in new[] { 4, 5 })
                File.WriteAllBytes(Path.Combine(nested.FullName, $"{size}.bin"), new byte[size]);
            Assert.Equal((2, 9L), host.DeleteEntry(folder.FullName));
            Assert.False(Directory.Exists(folder.FullName));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(Wu, "4|0|500", 4, 500L)]
    [InlineData(Wu, "3|0", null, null)]
    [InlineData(Do, "4|0|500", null, null)]
    [InlineData(Wu, "4|-1|500", null, null)]
    [InlineData(Wu, "4|0|500|1", null, null)]
    public async Task T7_OnlyLastValidWuFormat(CleanupZoneId zone, string fields, int? files, long? bytes)
    {
        var client = new Client(() => new()
        {
            Status = InterventionStatus.Completed,
            SummaryOutput = "VIRGIL|cleanup|DONE|2|0|3\r\nVIRGIL|cleanup|DONE|" + fields
        });
        var space = new Queue<long>([100, 160]);
        var result = await new WindowsSystemCleanupService(client, () => space.Dequeue()).RunAsync(zone, Token);
        Assert.Equal((files, bytes), (result.DeletedFiles, result.DeletedBytes));
        Assert.Equal(100, result.FreeBytesBefore);
        Assert.Equal(160, result.FreeBytesAfter);
    }

    [Fact]
    public async Task T7_GuardFailure()
    {
        const string message = Prefix + "le service TrustedInstaller est en cours d’exécution, une installation est probablement en cours. Réessayez plus tard" + Suffix;
        var client = new Client(() => new()
        {
            Status = InterventionStatus.PartialFailure, ExitCode = 3,
            SummaryOutput = "VIRGIL|cleanup|ERROR|" + message + "\nVIRGIL|cleanup|DONE|0|0|0"
        });
        var space = new Queue<long>([100, 160]);
        var result = await new WindowsSystemCleanupService(client, () => space.Dequeue()).RunAsync(Wu, Token);
        Assert.Equal(CleanupStepStatus.Failed, result.Status);
        Assert.Equal(message, Assert.Single(result.Errors));
        Assert.Equal(0, result.DeletedFiles);
        Assert.Equal(0, result.DeletedBytes);
    }

    [Theory]
    [InlineData(10000L)]
    [InlineData(null)]
    public async Task T8_MeasuredAndCounted(long? before)
    {
        var system = new SystemService(new(CleanupStepStatus.Completed, before, 15000, [], 4, 500));
        var step = Assert.Single((await Select(Execution(system), [Preview(Wu)])).Steps);
        Assert.Equal((4, 500L, false), (step.DeletedFiles, step.DeletedBytes, step.FileCountUnavailable));
        Assert.Equal($"4 fichiers supprimés définitivement ({F(500)} libérés)." +
            (before is null ? "" : $" Espace libre avant : {F(10000)}, après : {F(15000)}."), step.SpaceSummary);

        system = new(new(CleanupStepStatus.Completed, 10000, 15000, []));
        step = Assert.Single((await Select(Execution(system), [Preview(Do)])).Steps);
        Assert.Equal((0, 5000L, true), (step.DeletedFiles, step.DeletedBytes, step.FileCountUnavailable));
        Assert.Equal($"Espace libéré : {F(5000)} (espace libre avant : {F(10000)}, après : {F(15000)}).", step.SpaceSummary);
    }

    [Fact]
    public void T9_SeparateTotals()
    {
        static CleanupStepResult Step(CleanupZoneId id, int files, long bytes) =>
            new(Definition(id), CleanupStepStatus.Completed, files, bytes, 0, 0, TimeSpan.Zero, [])
            { FileCountUnavailable = id == Do };
        var report = new CleanupSessionReport(default, default, default,
            [Step(CleanupZoneId.UserTemporaryFiles, 2, 10), Step(Wu, 4, 500), Step(Do, 0, 5000), Step(CleanupZoneId.RecycleBin, 3, 30)], []);
        Assert.Equal(6, CleanupDeletionSummary.FileCount(report));
        Assert.Equal(510, CleanupDeletionSummary.FileBytes(report));
        Assert.Equal(5000L, CleanupDeletionSummary.UncountedBytes(report));
        var expected = $"6 fichiers supprimés définitivement ({F(510)} libérés), outils Windows : {F(5000)} libérés (nombre de fichiers non communiqué)";
        Assert.Equal(expected, CleanupDeletionSummary.Totals(report));
        Assert.StartsWith(expected + ". Corbeille :", ReportMapper.FromCleanup(report, 4).Summary);
        var counted = report with { Results = report.Results.Where(s => s.Zone.Id != Do).ToArray() };
        Assert.DoesNotContain("outils Windows", ReportMapper.FromCleanup(counted, 3).Summary);
    }

    [Fact]
    public void T10_OnlyAutoclean()
    {
        Assert.True(new ElevatedActionAllowlist().TryGet(InterventionId.CleanWindowsOld, "C:", out var spec));
        var command = Assert.Single(spec.Commands);
        Assert.Equal("cleanmgr.exe", command.FileName);
        Assert.Equal("/autoclean", Assert.Single(command.Arguments));
        Assert.False(command.NonInterruptible);
        Assert.False(spec.RebootRequiredOnSuccess);
        Assert.Equal(TimeSpan.FromMinutes(60), ElevatedCommandRunner.TimeoutFor(command.FileName));
        var method = typeof(ElevatedActionAllowlist).GetMethod("IsForbiddenArgument", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.False((bool)method.Invoke(null, ["/autoclean"])!);
    }

    [Theory]
    [InlineData(InterventionStatus.Completed, false, CleanupStepStatus.Completed, null)]
    [InlineData(InterventionStatus.Completed, true, CleanupStepStatus.PartialFailure, "Windows.old est toujours présent : Windows n'a pas supprimé l'ancienne installation.")]
    [InlineData(InterventionStatus.Failed, true, CleanupStepStatus.Failed, "cleanmgr.exe indisponible.")]
    [InlineData(InterventionStatus.PartialFailure, true, CleanupStepStatus.PartialFailure, "Windows.old : l'outil Windows a renvoyé le code 5.")]
    public async Task T11_VerifyWindowsOld(InterventionStatus status, bool exists, CleanupStepStatus expected, string? error)
    {
        var client = new Client(() => new()
        {
            Status = status, ExitCode = status == InterventionStatus.Completed ? 0 : 5,
            ReadableError = status == InterventionStatus.Failed ? "cleanmgr.exe indisponible." : ""
        });
        var service = new WindowsSystemCleanupService(client, () => 100, () => exists);
        var result = await service.RunAsync(Old, Token);
        Assert.Equal(expected, result.Status);
        Assert.Equal(error is null ? [] : new[] { error, Hint }, result.Errors);
        Assert.Equal(InterventionId.CleanWindowsOld, client.Received!.Id);
        Assert.True(client.Received.RequiresAdministrator);
    }

    private static CleanupZonePreview Previous() => Preview(Old) with
    {
        Definition = Definition(Old) with { IsExecutable = true, RequiresReinforcedConfirmation = true },
        ExaminedFileCount = 3, EligibleFileCount = 3, EligibleBytes = 1000
    };

    [Fact]
    public void T22_WindowsOldWarnsUsersLoss()
    {
        var root = Directory.CreateTempSubdirectory("VirgilOldText-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "previous.tmp"), "cache");
            var preview = new WindowsOldSource(root.FullName).Read(CancellationToken.None);
            Assert.NotNull(preview);
            Assert.Contains(@"Windows.old\Users", preview.Definition.NotTouched);
            Assert.Contains("seront définitivement supprimés", preview.Definition.NotTouched);
            Assert.DoesNotContain("Windows actuel, fichiers personnels et applications installées.", preview.Definition.NotTouched);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void T12_ManualOnly()
    {
        var row = Previous();
        Assert.True(CleanupSelectionPolicy.CanSelect(row));
        Assert.False(CleanupSelectionPolicy.CanGroupSelect(row));
        Assert.False(CleanupSelectionPolicy.IsIncludedInSelectAll(row));
        Assert.False(CleanupSelectionPolicy.IsSelectedByDefault(row));
        Assert.Null(CleanupSelectionPolicy.IneligibleReason(row));
        var preview = CleanupActionPreviewFactory.Create(row);
        Assert.Equal(RiskLevel.Critical, preview.RiskLevel);
        Assert.Equal(row.Definition.RootPath, Assert.Single(preview.Targets));
        var empty = Preview(Wu) with { EligibleFileCount = 0 };
        Assert.Equal("Rien à nettoyer pour l'instant : cache absent ou sans fichier.", CleanupSelectionPolicy.IneligibleReason(empty));
        Assert.Equal("Aucun fichier éligible.", CleanupSelectionPolicy.IneligibleReason(empty with { Errors = ["x"] }));
    }

    [Fact]
    public async Task T13_ConfirmedOnly()
    {
        var system = new SystemService(new(CleanupStepStatus.Completed, 1000, 9000, []));
        var execution = Execution(system);
        Assert.True((await execution.ExecuteSelectionAsync([Previous()], null, null, Token)).WasRefused);
        Assert.Equal("Sélection absente, non exécutable ou expirée.", (await Select(execution, [Preview(Old)])).RefusalReason);
        Assert.Empty(system.Calls);
        var step = Assert.Single((await Select(execution, [Previous()])).Steps);
        Assert.Equal(Old, Assert.Single(system.Calls));
        Assert.Equal(CleanupStepStatus.Completed, step.Status);
        Assert.Equal(8000, step.DeletedBytes);
        Assert.True(step.FileCountUnavailable);
    }

    [Fact]
    public void T19_CriticalSelection()
    {
        var row = Previous();
        Assert.Equal(RiskLevel.Critical, CleanupActionPreviewFactory.Create(row).RiskLevel);
        var preview = CleanupSelectionAction.CreatePreview([row]);
        Assert.Equal(RiskLevel.Critical, preview.RiskLevel);
        Assert.Equal("Nettoyage — confirmation récapitulative", preview.Title);
        Assert.Equal("3", preview.Parameters["Files"]);
        Assert.Equal("1000", preview.Parameters["Bytes"]);
        Assert.Equal(Reversibility.None, preview.Reversibility);
    }

    [Fact]
    public void T14_ApplicationUpdates()
    {
        var scan = CreateSystemScanReport(ScanMode.Deep);
        var report = ReportMapper.FromSystemScan(scan with { Updates = scan.Updates with { ApplicationUpdates = 3 } });
        Assert.Contains("Mises à jour d'applications disponibles : 3", report.SimpleView);
        Assert.DoesNotContain("Mises à jour disponibles :", report.SimpleView);
    }

    private static SystemScanReport CreateSystemScanReport(ScanMode mode)
    {
        return new SystemScanReport(
            DateTimeOffset.Now,
            mode,
            TimeSpan.FromSeconds(2),
            "Stable",
            new WindowsScanInfo("Windows", "11", "26100", "x64", "x64", "PC", TimeSpan.FromHours(4), DateTimeOffset.Now),
            new ProcessorScanInfo("CPU", 8, 20, ScanSeverity.Healthy, "Stable"),
            new MemoryScanInfo(1000, 500, 500, 50, ScanSeverity.Healthy, "Stable"),
            Array.Empty<DiskScanInfo>(),
            Array.Empty<ProcessScanInfo>(),
            new NetworkScanInfo("Ethernet", "Ethernet", "Actif", 1_000_000_000, "N/A", "N/A", Array.Empty<string>()),
            new CleanupScanInfo(mode == ScanMode.Deep, 0, 0, Array.Empty<string>(), Array.Empty<string>()),
            Array.Empty<ScanFinding>(),
            new[] { "Surveiller" },
            Array.Empty<string>());
    }

    private static CleanupZoneDefinition Definition(CleanupZoneId id) => CleanupZoneCatalog.CreateDefault().Single(zone => zone.Id == id);
    private static CleanupZonePreview Preview(CleanupZoneId id) => new(Definition(id), DateTimeOffset.UtcNow, 1, 1, 0, 0, [], []);
    private static CleanupExecutionService Execution(ISystemCleanupService? system = null) =>
        new(new CleanupDisk(), TestPlans.Authority, systemCleanup: system);
    private static Task<CleanupSelectionResult> Select(CleanupExecutionService executor, CleanupZonePreview[] rows,
        CancellationToken token = default, IProgress<CleanupProgress>? progress = null)
    {
        var preview = CleanupSelectionAction.CreatePreview(rows);
        var level = RiskConfirmationPolicy.RequiredLevel(preview.RiskLevel);
        var plan = TestPlans.Authority.Issue(preview, new(level,
            level == ConfirmationLevel.Critical ? ConfirmationService.ExpectedCriticalText(preview) : null));
        return executor.ExecuteSelectionAsync(rows, plan, progress, token);
    }

    private static Task<ElevatedCommandResult> Run(Host host, CancellationToken token = default) =>
        new SystemCleanupRunner(host, new FakeTimeProvider(), Path.Combine(Path.GetTempPath(), "Windows", "System32")).RunAsync(token);

    private sealed class Host : ISystemCleanupHost
    {
        public List<string> Operations { get; } = [];
        public Dictionary<string, WindowsUpdateServiceState> States { get; } = new()
        { ["TrustedInstaller"] = WindowsUpdateServiceState.Stopped, ["wuauserv"] = WindowsUpdateServiceState.Running, ["bits"] = WindowsUpdateServiceState.Running };
        public FileAttributes? Root { get; init; } = FileAttributes.Directory;
        public string[] Entries { get; init; } = ["a.bin", "b.bin", "c"];
        public Func<string, bool> Stop { get; init; } = _ => true;
        public Func<string, bool> Start { get; init; } = _ => true;
        public Action<string>? Delete { get; init; }

        public bool RebootPending { get; init; }
        public bool Missing { get; init; }
        public int Reads { get; private set; }
        public int Inspections { get; private set; }
        public bool IsRebootPending() => RebootPending;
        public WindowsUpdateServiceInfo InspectService(string name)
        {
            Inspections++;
            return new(States[name], false);
        }
        public WindowsUpdateServiceState ReadServiceState(string name)
        {
            Reads++;
            if (Missing && name == "TrustedInstaller") throw new InvalidOperationException("service introuvable");
            return States[name];
        }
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

    private sealed class Client(Func<ElevatedInterventionResult> execute) : IInterventionElevatedHelperClient
    {
        public InterventionDefinition? Received { get; private set; }
        public Task<ElevatedInterventionResult> ExecuteAsync(InterventionDefinition definition, CancellationToken cancellationToken)
        { Received = definition; return Task.FromResult(execute()); }
    }

}
