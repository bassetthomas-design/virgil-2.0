using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Virgil.Contracts;
using Virgil.Contracts.Applications;
using Virgil.Core.Applications;
using Virgil.Core.Cleanup;
using Virgil.Core.Interventions;
using Virgil.Core.Processes;
using Virgil.Core.Resources;
using Virgil.Core.Scanning;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC27ScanTests
{
    private static readonly string[] OldAdvice =
    [
        "Conserver ces composants. Virgil bloque leur désinstallation depuis le module Applications.",
        "Utiliser le module Applications pour analyser individuellement. Aucune désinstallation n'est exécutée depuis le scan.",
        "Ouvrir le module Applications pour examiner les programmes désinstallables individuellement.",
        "Valider explicitement les applications marquées attention avant de lancer leur désinstalleur officiel.",
        "Ne pas supprimer manuellement les dossiers d'applications inconnues.",
        "Le module Microsoft.WinGet.Client peut être installé après confirmation pour une analyse indépendante de la langue.",
        "Installer ou réparer App Installer/WinGet pour analyser les mises à jour applicatives.",
        "WinGet disponible. L'analyse approfondie peut prévisualiser les mises à jour.",
        "Windows Update propose des mises à jour disponibles : ouvrez Windows Update ou utilisez « Tout mettre à jour ».",
        "Rien à faire pour l'instant : le processeur travaille beaucoup, mais sans excès " + "durable."
    ];

    [Theory]
    [InlineData("cpu-usage", "Mesure indisponible.", "97,0 %", "Pourquoi : le processeur était occupé à 97,0 % lors d'une seule mesure de 0,35 seconde pendant le scan.")]
    [InlineData("resources-cpu-sustained", "Mesure indisponible.", "97,0 %", "Pourquoi : le processeur est resté occupé à 97,0 % en moyenne pendant l'observation courte du scan (environ une seconde).")]
    [InlineData("memory-usage", "Mesure indisponible.", "97,0 %", "Pourquoi : 97,0 % de la mémoire vive est utilisée.")]
    [InlineData("resources-memory-high", "Mesure indisponible.", "97,0 %", "Pourquoi : 97,0 % de la mémoire vive est utilisée en moyenne pendant l'observation courte du scan.")]
    [InlineData("disk-C:", "Mesure indisponible.", "97,0 %", "Pourquoi : le disque C: est rempli à 97,0 %.")]
    [InlineData("network-active-interface", "Mesure indisponible.", null, "Pourquoi : aucune connexion réseau active n'a été trouvée pendant le scan.")]
    [InlineData("partial-error-1", "Mesure indisponible.", null, "Pourquoi : une mesure n'a pas pu être lue pendant le scan (Mesure indisponible).")]
    [InlineData("cleanup-potential-warning", "Mesure indisponible.", "97,0 %", "Pourquoi : l'analyse a trouvé 97,0 % de fichiers temporaires récupérables.")]
    [InlineData("cleanup-potential-attention", "Mesure indisponible.", "97,0 %", "Pourquoi : l'analyse a trouvé 97,0 % de fichiers temporaires récupérables.")]
    [InlineData("updates-preview", "Mesure indisponible.", "97,0 %", "Pourquoi : mises à jour d'applications disponibles : 97,0 %.")]
    [InlineData("updates-sensitive-preview", "Mesure indisponible.", "97,0 %", "Pourquoi : mises à jour qui touchent des éléments sensibles : 97,0 %.")]
    [InlineData("interventions-recommended", "Mesure indisponible.", "97,0 %", "Pourquoi : réparations proposées après les vérifications : 97,0 %.")]
    [InlineData("applications-unknown", "Mesure indisponible.", "97,0 %", "Pourquoi : applications mal identifiées (origine ou désinstallation peu fiable) : 97,0 %.")]
    [InlineData("applications-protected", "Mesure indisponible.", "97,0 %", "Pourquoi : composants protégés (pilotes, sécurité, système) : 97,0 %.")]
    [InlineData("applications-large", "Mesure indisponible.", "97,0 %", "Pourquoi : applications de plus de 1 Go : 97,0 %.")]
    [InlineData("process-memory", "Le processus Jeu utilise une quantité importante de mémoire physique.", "2 Go",
        "Pourquoi : le processus Jeu utilise une quantité importante de mémoire physique (2 Go).")]
    [InlineData("memory-usage", "La mémoire physique utilisée dépasse le seuil de surveillance.", null,
        "Pourquoi : la mémoire physique utilisée dépasse le seuil de surveillance.")]
    [InlineData("autre", "CPU très chargé.", null, "Pourquoi : CPU très chargé.")]
    public void T1_Why_explains_the_measurement(string id, string description, string? value, string expected) =>
        Assert.Equal(expected, ScanRecommendationText.Why(Finding(id, value) with { Description = description }));

    [Fact]
    public void T2_Details_are_actionable_and_match_the_specification()
    {
        var constants = AdviceConstants();
        Assert.Equal(29, constants.Length);
        Assert.All(constants, advice =>
        {
            var detail = ScanRecommendationText.Detail(advice);
            Assert.StartsWith(advice + " ", detail);
            Assert.Single(Regex.Matches(detail, "Où :"));
            Assert.Equal(!advice.StartsWith("Rien à faire pour l'instant", StringComparison.Ordinal),
                detail.Contains("Ce que ça apporte :", StringComparison.Ordinal));
            AssertActionable(detail);
            Assert.DoesNotContain("% de", detail);
            Assert.DoesNotContain("fois plus", detail);
        });

        Assert.Equal("Nettoyage disque : lancez X.", ScanRecommendationText.Detail("Nettoyage disque : lancez X."));
        Assert.Equal(ScanAdvice.CpuBusy + " Où : menu RESSOURCES, bouton « ANALYSER RESSOURCES », si le PC rame.",
            ScanRecommendationText.Detail(ScanAdvice.CpuBusy));
        Assert.Equal(ScanAdvice.WingetModule + " Ce que ça apporte : une liste des mises à jour qui ne dépend plus de la langue de Windows. Où : menu MISES À JOUR, bouton « INSTALLER LE MODULE WINGET » ; Virgil vous demande confirmation avant d'installer.",
            ScanRecommendationText.Detail(ScanAdvice.WingetModule));
        Assert.Equal(ScanAdvice.WindowsUpdateUnknown + " Ce que ça apporte : vous savez si Windows est à jour. Où : menu MISES À JOUR, bouton « OUVRIR WINDOWS UPDATE ». La raison exacte figure dans les erreurs du rapport.",
            ScanRecommendationText.Detail(ScanAdvice.WindowsUpdateUnknown));
    }

    [Fact]
    public void T3_Details_reference_existing_labels()
    {
        var app = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App");
        var xaml = SourceFiles(app, "*.xaml").Select(File.ReadAllText).ToArray();
        XNamespace key = "http://schemas.microsoft.com/winfx/2006/xaml";
        var navigation = XDocument.Load(Path.Combine(app, "Themes", "TacticalHudTheme.xaml"))
            .Descendants().Where(element => ((string?)element.Attribute(key + "Key"))?.StartsWith("Navigation.", StringComparison.Ordinal) == true)
            .Select(element => element.Value).ToArray();

        foreach (var detail in AdviceConstants().Select(ScanRecommendationText.Detail).Append("« VOIR LE DERNIER RAPPORT »"))
        {
            foreach (Match label in Regex.Matches(detail, @"«\s(.+?)\s»"))
                Assert.Contains(xaml, source => source.Contains($"\"{label.Groups[1].Value}\"", StringComparison.Ordinal));

            foreach (Match menu in Regex.Matches(detail, @"\bmenu ([A-ZÀ-Ý][A-ZÀ-Ý ]*[A-ZÀ-Ý])\b"))
                Assert.Contains(menu.Groups[1].Value, navigation);
        }
    }

    [Fact]
    public void T4_Detailed_preserves_order_and_prefers_the_most_severe_finding()
    {
        var f1 = Finding("resources-cpu-sustained", "97,0 %", ScanAdvice.CpuHigh, ScanSeverity.Critical);
        var f2 = Finding("cpu-usage", "88,0 %", ScanAdvice.CpuHigh, ScanSeverity.Warning);
        var f3 = Finding("memory-usage", "70,0 %", ScanAdvice.MemoryNormal);
        const string diagnostic = "Explorer : relancez-le.";
        var report = new SystemScanReport(default, ScanMode.Deep, TimeSpan.Zero, "Stable",
            new("", "", "", "", "", "", TimeSpan.Zero, default), new("", 1, 0, ScanSeverity.Healthy, ""),
            new(1, 1, 0, 0, ScanSeverity.Healthy, ""), [], [], new("", "", "", 0, "", "", []),
            new(false, 0, 0, [], []), [f1, f2, f3],
            [ScanAdvice.CpuHigh, ScanAdvice.MemoryNormal, ScanAdvice.UptimeWeek, diagnostic], []);

        var detailed = ScanRecommendationText.Detailed(report);
        Assert.Equal([
            ScanRecommendationText.Why(f1) + " " + ScanRecommendationText.Detail(ScanAdvice.CpuHigh),
            ScanRecommendationText.Why(f3) + " " + ScanRecommendationText.Detail(ScanAdvice.MemoryNormal),
            ScanRecommendationText.Detail(ScanAdvice.UptimeWeek), diagnostic
        ], detailed);
        Assert.StartsWith("Pourquoi : le processeur est resté occupé à 97,0 %", detailed[0]);
        Assert.Empty(ScanRecommendationText.Detailed(report with { Recommendations = [] }));
    }

    [Fact]
    public async Task T5_Application_advice_is_shared_and_deduplicated_in_the_report()
    {
        var service = new SystemScanService(new CleanupStub(), new UpdatesStub(), new InterventionsStub(),
            new ResourcesStub(), new InventoryStub());
        var report = await service.RunAsync(ScanMode.Deep, null, default);

        Assert.Equal([ScanAdvice.UninstallableApplications, ScanAdvice.CautionApplications, ScanAdvice.UnknownApplications],
            report.Applications.Recommendations);
        Assert.Equal(ScanAdvice.ProtectedApplications,
            Assert.Single(report.Findings, finding => finding.Id == "applications-protected").Recommendation);
        Assert.Equal(ScanAdvice.LargeApplications,
            Assert.Single(report.Findings, finding => finding.Id == "applications-large").Recommendation);
        Assert.Equal(ScanAdvice.UnknownApplications,
            Assert.Single(report.Findings, finding => finding.Id == "applications-unknown").Recommendation);
        Assert.Single(report.Recommendations, advice => advice == ScanAdvice.UnknownApplications);
        Assert.All(OldAdvice.Take(5), advice => Assert.DoesNotContain(advice, report.Recommendations));
    }

    [Fact]
    public async Task T6_WinGet_and_Windows_Update_use_readable_advice()
    {
        var deep = UpdateScanRequest.DeepPreview with { IncludeDriverInventory = false };
        const string reason = "Recherche Windows Update incomplète ; ouvrez Windows Update pour vérifier.";
        var unknown = await ScanUpdatesAsync(true, deep, new("inconnu", 0, reason, reason));
        Assert.True(unknown.IsWingetClientModuleMissing);
        Assert.Contains(ScanAdvice.WingetModule, unknown.Recommendations);
        Assert.DoesNotContain(unknown.Recommendations, advice => advice.Contains("Microsoft.WinGet.Client", StringComparison.Ordinal));
        Assert.Contains(ScanAdvice.WindowsUpdateUnknown, unknown.Recommendations);
        Assert.DoesNotContain(reason, unknown.Recommendations);
        Assert.Contains(reason, unknown.Errors);
        Assert.Equal(reason, unknown.WindowsUpdate.UnavailableReason);

        var available = await ScanUpdatesAsync(true, deep,
            new("mises à jour détectées", 2, "2 mises à jour Windows Update détectées."));
        Assert.Contains(ScanAdvice.WindowsUpdateAvailable, available.Recommendations);
        Assert.Contains(ScanAdvice.WingetAvailable,
            (await ScanUpdatesAsync(true, UpdateScanRequest.QuickAvailability)).Recommendations);
        Assert.Contains(ScanAdvice.WingetMissing,
            (await ScanUpdatesAsync(false, UpdateScanRequest.QuickAvailability)).Recommendations);
        Assert.Contains(ScanAdvice.WingetMissing, (await ScanUpdatesAsync(false, deep)).Recommendations);
    }

    [Fact]
    public void T7_Old_advice_is_absent_from_source()
    {
        var source = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src");
        foreach (var path in SourceFiles(source, "*.cs"))
        {
            var text = File.ReadAllText(path);
            Assert.All(OldAdvice, old => Assert.DoesNotContain(old, text, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void T8_CPU_advice_distinguishes_the_single_measurement_from_the_average()
    {
        Assert.DoesNotContain("durable", ScanAdvice.CpuBusy);
        Assert.Contains("une seule mesure", ScanRecommendationText.Why(Finding("cpu-usage", "88,0 %")));
        Assert.Contains("en moyenne", ScanRecommendationText.Why(Finding("resources-cpu-sustained", "97,0 %")));
    }

    [Fact]
    public void T9_The_report_and_beta_warning_are_wired()
    {
        var app = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src", "Virgil.App");
        var main = File.ReadAllText(Path.Combine(app, "MainWindow.xaml.cs"));
        Assert.Single(Regex.Matches(main, Regex.Escape("""string.Join("\n\n", ScanRecommendationText.Detailed(report))""")));
        Assert.Single(Regex.Matches(main, Regex.Escape("Pourquoi, intérêt et où cliquer : « VOIR LE DERNIER RAPPORT ».")));
        var warning = File.ReadAllText(Path.Combine(app, "AlphaWarningWindow.xaml.cs"));
        Assert.Contains("version bêta", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("version " + "alpha", warning, StringComparison.Ordinal);
    }

    private static ScanFinding Finding(string id, string? value, string advice = ScanAdvice.CpuBusy,
        ScanSeverity severity = ScanSeverity.Attention) => new(id, "Test", "Mesure", "Mesure indisponible.", value, severity, advice);

    private static string[] AdviceConstants() => typeof(ScanAdvice).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!).ToArray();

    private static IEnumerable<string> SourceFiles(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));

    private static void AssertActionable(string advice)
    {
        Assert.DoesNotContain("surveill", advice, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"^(Vérifier|Examiner|Consulter|Valider|Comparer|Surveiller)\b", advice);
        Assert.DoesNotMatch(@"\b[Vv]érifier\b", advice);
        if (!advice.StartsWith("Rien à faire pour l'instant", StringComparison.Ordinal))
            Assert.Matches(@"(?i)\b(ouvrez|redémarrez|relancez|fermez|regardez|déplacez|supprimez|lancez|cochez|lisez|vérifiez|utilisez|installez|désinstallez|libérez)\b", advice);
    }

    private static Task<UpdateScanReport> ScanUpdatesAsync(bool available, UpdateScanRequest request,
        WindowsUpdateProbeResult? result = null)
    {
        var runner = new UpdateRunner(available);
        var status = new WindowsUpdateStatusService(new EmptyPendingRebootProbe(), result is null ? null : new WindowsReader(result));
        var service = new WingetUpdateScanService(new(runner, ["winget.exe"]), runner, new(), status, new(runner));
        return service.ScanAsync(request, null, default);
    }

    private sealed class UpdateRunner(bool available) : IProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(request.FileName == "powershell.exe"
                ? new ProcessRunResult(0, "VIRGIL_MODULE_MISSING", "")
                : request.Arguments.Contains("--version")
                    ? new ProcessRunResult(available ? 0 : 1, available ? "v1.30.0" : "", "")
                    : new ProcessRunResult(0, "No applicable upgrade found.", ""));

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class WindowsReader(WindowsUpdateProbeResult result) : IWindowsUpdateReader
    {
        public Task<WindowsUpdateProbeResult> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(result);
    }

    private sealed class CleanupStub : ICleanupService
    {
        public CleanupPreview PreviewTemporaryFiles() => new(DateTimeOffset.Now, []);
    }

    private sealed class UpdatesStub : IUpdateScanService
    {
        public Task<UpdateScanReport> ScanAsync(UpdateScanRequest request, IProgress<string>? progress, CancellationToken cancellationToken) =>
            Task.FromResult(new UpdateScanReport { Scope = request.Scope });
    }

    private sealed class InterventionsStub : IInterventionDiagnosticService
    {
        public Task<IReadOnlyList<InterventionDiagnostic>> DiagnoseAllAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InterventionDiagnostic>>([]);

        public Task<InterventionDiagnostic> DiagnoseAsync(InterventionId id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ResourcesStub : IResourceMonitoringService
    {
        public Task<ResourceAnalysisReport> AnalyzeAsync(ResourceAnalysisRequest request, IProgress<ResourceProgress>? progress,
            CancellationToken cancellationToken) => Task.FromResult(new ResourceAnalysisReport());
    }

    private sealed class InventoryStub : IApplicationInventoryService
    {
        public Task<ApplicationInventoryReport> InventoryAsync(IProgress<ApplicationInventoryProgress>? progress,
            CancellationToken cancellationToken) => Task.FromResult(new ApplicationInventoryReport
        {
            Applications =
            [
                new() { Id = "safe", RiskLevel = ApplicationRiskLevel.SafeToUninstall, CanUninstall = true },
                new() { Id = "caution", RiskLevel = ApplicationRiskLevel.Caution },
                new() { Id = "unknown", RiskLevel = ApplicationRiskLevel.Unknown },
                new() { Id = "protected", RiskLevel = ApplicationRiskLevel.Protected },
                new() { Id = "large", RiskLevel = ApplicationRiskLevel.SafeToUninstall, EstimatedSizeBytes = 2L * 1024 * 1024 * 1024 }
            ]
        });
    }
}
