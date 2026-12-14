using System.Globalization;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Contracts.Diagnostic;

namespace Virgil.Core.Diagnostic;

public sealed record WindowsErrorSummary(int Count, IReadOnlyList<string> MainSources);
public sealed record DeviceProblem(string Name, uint Status, uint ProblemCode);
public sealed record StartupEntry(string Name, string Source, DiagnosticValue<string> Impact);
public sealed record DiagnosticSignals(DiagnosticValue<WindowsErrorSummary> Errors,
    DiagnosticValue<IReadOnlyList<DeviceProblem>> Devices, DiagnosticValue<IReadOnlyList<StartupEntry>> Startup,
    DiagnosticValue<IReadOnlyList<ProcessResourceInfo>> Processes)
{
    public static DiagnosticSignals Unavailable { get; } = new(
        DiagnosticValue<WindowsErrorSummary>.Unavailable("Journal System indisponible."),
        DiagnosticValue<IReadOnlyList<DeviceProblem>>.Unavailable("Périphériques indisponibles."),
        DiagnosticValue<IReadOnlyList<StartupEntry>>.Unavailable("Démarrage indisponible."),
        DiagnosticValue<IReadOnlyList<ProcessResourceInfo>>.Unavailable("Identité des processus indisponible."));
}
public interface IDiagnosticSignalSource
{
    Task<DiagnosticSignals> ReadAsync(CancellationToken cancellationToken);
}
public enum DiagnosticSuggestion { None, Cleanup, Updates, Close, StartupLater }
public sealed record DiagnosticIssue(string Id, string Title, string Description, int Severity, int Impact,
    string Category, DiagnosticSuggestion Suggestion = DiagnosticSuggestion.None, ProcessResourceInfo? Process = null,
    string? Recommendation = null);
public sealed record HealthScore(int Value, bool IsPartial)
{
    public int FailedReadCount { get; init; }
}

/// <summary>Analyse pure. Poids maximaux par catégorie : CPU 20, GPU 20, disque 30,
/// espace 10, erreurs 10, pilotes 10, processus 5, charge 10 (processeur et mémoire ensemble). Le score est borné entre 0 et 100.
/// Une catégorie indisponible ne produit aucune pénalité ; le démarrage non mesuré vaut 0.</summary>
public static class DiagnosticAnalyzer
{
    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
        { "steam", "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper", "Battle.net", "Agent", "UbisoftConnect", "upc" };
    public static bool IsLauncher(string name) => Launchers.Contains(name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name);
    public const double LoadThresholdPercent = 85;
    public static readonly TimeSpan LoadMinimumGap = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LoadMaximumGap = TimeSpan.FromMinutes(5);

    public static double? CpuLoad(DiagnosticSnapshot snapshot) =>
        snapshot.Cpu.TotalPercent is { IsAvailable: true } cpu && double.IsFinite(cpu.Value) && cpu.Value >= 0
            ? cpu.Value : null;

    public static double? MemoryLoad(DiagnosticSnapshot snapshot)
    {
        var total = snapshot.Memory.TotalBytes;
        var available = snapshot.Memory.AvailableBytes;
        if (!total.IsAvailable || !available.IsAvailable || !double.IsFinite(total.Value) ||
            !double.IsFinite(available.Value) || total.Value <= 0 || available.Value < 0 || available.Value > total.Value)
            return null;
        return 100 * (total.Value - available.Value) / total.Value;
    }

    private static bool IsKnownLauncher(ProcessDiagnostic process)
    {
        if (!IsLauncher(process.Name)) return false;
        if (!process.Name.Equals("Agent", StringComparison.OrdinalIgnoreCase) &&
            !process.Name.Equals("Agent.exe", StringComparison.OrdinalIgnoreCase)) return true;
        // Agent.exe est un nom générique : exiger aussi une preuve Blizzard/Battle.net.
        return process.Path.IsAvailable && (process.Path.Value.Contains("Battle.net", StringComparison.OrdinalIgnoreCase) ||
            process.Path.Value.Contains("Blizzard", StringComparison.OrdinalIgnoreCase)) ||
            process.Publisher.IsAvailable && process.Publisher.Value.Contains("Blizzard", StringComparison.OrdinalIgnoreCase);
    }
    private static bool IsDistributedComSource(string source)
    {
        var countStart = source.LastIndexOf(" (", StringComparison.Ordinal);
        if (countStart >= 0 && source.EndsWith(')')
            && int.TryParse(source.AsSpan(countStart + 2, source.Length - countStart - 3),
                NumberStyles.None, CultureInfo.InvariantCulture, out _))
            source = source[..countStart];

        return source.Equals("Microsoft-Windows-DistributedCOM", StringComparison.OrdinalIgnoreCase)
            || source.Equals("DistributedCOM", StringComparison.OrdinalIgnoreCase);
    }

    public static DiagnosticFindings Analyze(DiagnosticSnapshot snapshot, DiagnosticSignals signals, DiagnosticSnapshot? previous = null, bool updatesDetected = true)
    {
        var issues = new List<DiagnosticIssue>();
        var missing = new List<string>();
        var failures = new HashSet<string>(StringComparer.Ordinal);
        void Missing(string name, string? reason, bool failed = false)
        {
            missing.Add((failed ? "Lecture en échec — " : "Non mesuré sur ce PC — ") + name + " : " + reason);
            if (failed) failures.Add(name);
        }
        void Category(string name, params DiagnosticValue<double>[] values)
        {
            var failed = values.FirstOrDefault(v => !v.IsAvailable && v.IsReadFailure);
            if (failed is not null) Missing(name, failed.Reason, true);
        }
        Category("CPU", snapshot.Cpu.TotalPercent, snapshot.Cpu.CurrentMhz, snapshot.Cpu.NominalMhz);
        Category("Mémoire", snapshot.Memory.TotalBytes, snapshot.Memory.UsedBytes, snapshot.Memory.CachedBytes,
            snapshot.Memory.CompressedBytes, snapshot.Memory.AvailableBytes, snapshot.Memory.CommittedBytes);
        void Temperature(string id, string name, DiagnosticValue<double> value, string category)
        {
            if (!value.IsAvailable) { Missing(name, value.Reason, value.IsReadFailure); return; }
            if (value.Value >= 90) issues.Add(new(id, name + " : ça chauffe", "Température d'au moins 90 °C. Vérifiez la ventilation et réduisez la charge.", 3, 20, category));
        }
        Temperature("cpu.hot", "Processeur", snapshot.Cpu.TemperatureCelsius, "cpu");
        if (snapshot.Gpu.Count == 0) Missing("Température GPU", "aucun capteur exposé.");
        foreach (var gpu in snapshot.Gpu) Temperature("gpu.hot." + gpu.Id, gpu.Id, gpu.TemperatureCelsius, "gpu");
        var physical = snapshot.Disks.Where(d => d.Kind == "Disque physique").ToArray();
        if (physical.Length == 0) Missing("Prédiction de panne", "aucun disque physique observé.");
        foreach (var disk in snapshot.Disks)
        {
            Category("Stockage " + disk.Id, disk.ReadBytesPerSecond, disk.WriteBytesPerSecond, disk.ResponseMilliseconds);
            if (disk.Kind == "Disque physique")
            {
                if (!disk.Health.IsAvailable) Missing(disk.Id, disk.Health.Reason, disk.Health.IsReadFailure);
                else if (disk.Health.Value == "Défaillance prédite par Windows") issues.Add(new("disk.failure." + disk.Id,
                    "Disque : sauvegardez maintenant", disk.Id + " : Windows prédit une défaillance. Sauvegardez vos fichiers et faites contrôler le disque.", 4, 30, "disk"));
            }
            if (disk.Kind != "Volume") continue;
            if (!disk.TotalBytes.IsAvailable || !disk.FreeBytes.IsAvailable || disk.TotalBytes.Value <= 0)
            { Missing("Espace " + disk.Id, disk.FreeBytes.Reason ?? disk.TotalBytes.Reason ?? "capacité invalide.", disk.FreeBytes.IsReadFailure || disk.TotalBytes.IsReadFailure || disk.TotalBytes.IsAvailable && disk.TotalBytes.Value <= 0); continue; }
            if (disk.FreeBytes.Value < 10L * 1024 * 1024 * 1024 || disk.FreeBytes.Value / disk.TotalBytes.Value < .1)
                issues.Add(new("space." + disk.Id, disk.Id + " : un peu à l'étroit", "Moins de 10 % ou de 10 Go libres. Ouvrez Nettoyage pour examiner les propositions, sans sélection imposée.", 2, 10, "space", DiagnosticSuggestion.Cleanup));
        }
        if (!snapshot.Disks.Any(d => d.Kind == "Volume")) Missing("Espace libre", "aucun volume observé.");
        if (!signals.Errors.IsAvailable) Missing("Erreurs Windows", signals.Errors.Reason, signals.Errors.IsReadFailure);
        else if (signals.Errors.Value.Count > 0)
        {
            var errors = signals.Errors.Value;
            var distributedComOnly = errors.MainSources.Count > 0 && errors.MainSources.All(IsDistributedComSource);
            var description = $"{errors.Count} événements Critique/Erreur dans System sur les dernières 24 heures. Sources principales : {string.Join(", ", errors.MainSources)}. Aucun message personnel collecté.";
            if (distributedComOnly)
                description += " Les erreurs DistributedCOM sont fréquentes et le plus souvent sans gravité ; aucune mise à jour n'est proposée.";
            issues.Add(new("windows.errors", "Windows a quelques réclamations", description, 2, 10, "errors",
                !distributedComOnly && updatesDetected ? DiagnosticSuggestion.Updates : DiagnosticSuggestion.None,
                Recommendation: !distributedComOnly && !updatesDetected
                    ? "Aucune mise à jour d'application détectée au dernier scan approfondi (Windows Update et pilotes non comptés) : aucune action proposée par Virgil." : null));
        }
        if (!signals.Devices.IsAvailable) Missing("Pilotes", signals.Devices.Reason, signals.Devices.IsReadFailure);
        else foreach (var device in signals.Devices.Value)
        {
            var description = $"Code problème {device.ProblemCode}, statut {device.Status}.";
            if (updatesDetected) description += " Consultez Mises à jour avant toute intervention.";
            issues.Add(new("device." + device.Name + "." + device.ProblemCode,
                device.Name + " : périphérique en échec", description, 3, 10, "devices",
                updatesDetected ? DiagnosticSuggestion.Updates : DiagnosticSuggestion.None,
                Recommendation: updatesDetected ? null
                    : "Aucune mise à jour d'application détectée au dernier scan approfondi (Windows Update et pilotes non comptés) : vérifiez ce périphérique dans le Gestionnaire de périphériques de Windows."));
        }
        if (!signals.Processes.IsAvailable) Missing("Processus", signals.Processes.Reason, signals.Processes.IsReadFailure);
        else foreach (var p in snapshot.Processes.Where(IsKnownLauncher))
        {
            if (!p.CpuPercent.IsAvailable || !p.WorkingSetBytes.IsAvailable) Missing(p.Name, "consommation indisponible.");
            var target = signals.Processes.Value.FirstOrDefault(t => t.ProcessId == p.Pid && t.Name == p.Name && p.Path.IsAvailable && t.Path == p.Path.Value);
            var overThreshold = (p.CpuPercent.IsAvailable && p.CpuPercent.Value >= 20) ||
                (p.WorkingSetBytes.IsAvailable && p.WorkingSetBytes.Value >= 512L * 1024 * 1024);
            // Review interdit la fermeture, mais permet un constat purement informatif sans cible.
            if (target is { Status: ProcessResourceStatus.Review, CanCloseGracefully: false } && overThreshold)
            {
                var name = p.Name.Equals("steam", StringComparison.OrdinalIgnoreCase) ? "Steam" : p.Name;
                issues.Add(new("process." + p.Pid, name + " : lanceur gourmand en arrière-plan",
                    "Il tourne dans la zone de notification. Quittez-le depuis son icône (clic droit → Quitter) si vous ne l'utilisez pas, ou laissez « Tout mettre à jour » s'en charger.",
                    1, 5, "process"));
                continue;
            }
            // La politique de fermeture conserve toutes ses exclusions.
            if (target is null || target.IsCriticalSystemProcess || !target.CanCloseGracefully || !target.CanForceClose ||
                target.StartedAt is null || string.IsNullOrWhiteSpace(target.Path) || target.Name.Contains("virgil", StringComparison.OrdinalIgnoreCase)) continue;
            if ((p.CpuPercent.IsAvailable && p.CpuPercent.Value >= 20) || (p.WorkingSetBytes.IsAvailable && p.WorkingSetBytes.Value >= 512L * 1024 * 1024))
                issues.Add(new("process." + p.Pid, p.Name + " : lanceur gourmand", "Ce lanceur utilise au moins 20 % CPU ou 512 Mo de RAM. Si vous ne l'utilisez pas, vous pouvez proposer sa fermeture. Une activité utile reste possible.", 1, 5, "process", DiagnosticSuggestion.Close, target));
        }
        var gap = previous is null ? TimeSpan.Zero : snapshot.CapturedAtUtc - previous.CapturedAtUtc;
        var comparable = previous is not null && gap >= LoadMinimumGap && gap <= LoadMaximumGap;
        var pending = new List<string>();
        void Load(string id, string title, string name, string description, Func<DiagnosticSnapshot, double?> read)
        {
            if (read(snapshot) is not { } current || current < LoadThresholdPercent) return;
            if (comparable && read(previous!) is { } prior && prior >= LoadThresholdPercent)
                issues.Add(new(id, title, string.Format(CultureInfo.InvariantCulture, description, prior, current), 2, 10, "load"));
            else
                pending.Add(name + " " + current.ToString("0", CultureInfo.InvariantCulture) + " %");
        }
        Load("cpu.load", "Processeur : très sollicité", "processeur",
            "Charge totale d'au moins 85 % sur deux relevés consécutifs ({0:0} % puis {1:0} %). Un jeu, un calcul ou une mise à jour peut l'expliquer.", CpuLoad);
        Load("memory.load", "Mémoire : presque pleine", "mémoire",
            "Au moins 85 % de la mémoire utilisée sur deux relevés consécutifs ({0:0} % puis {1:0} %). Des programmes ouverts en arrière-plan peuvent l'expliquer.", MemoryLoad);
        // Le démarrage est informatif : aucun de ses signaux ne pondère la note.
        var ordered = issues.OrderByDescending(i => i.Severity).ThenByDescending(i => i.Impact).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray();
        var penalty = ordered.GroupBy(i => i.Category).Sum(g => g.Max(i => i.Impact));
        return new DiagnosticFindings(snapshot, signals, ordered, new HealthScore(Math.Clamp(100 - penalty, 0, 100), failures.Count > 0) { FailedReadCount = failures.Count }, missing.Distinct().ToArray())
        {
            PendingLoad = pending.Count == 0 ? string.Empty : "Charge élevée sur ce relevé (" + string.Join(", ", pending) +
                "). Actualisez le diagnostic dans quelques secondes pour vérifier qu'elle dure."
        };
    }
}
