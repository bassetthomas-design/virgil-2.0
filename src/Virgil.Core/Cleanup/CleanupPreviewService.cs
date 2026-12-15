using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Virgil.Contracts;

namespace Virgil.Core.Cleanup;

public sealed class CleanupPreviewService : ICleanupService, ICleanupPreviewService
{
    private readonly IReadOnlyList<CleanupZoneDefinition> _zones;
    private readonly Func<DateTimeOffset> _now;
    private readonly CleanupSafetyClassifier _safetyClassifier;
    private readonly IRecycleBinService _recycleBinService;

    public CleanupPreviewService()
        : this(CleanupZoneCatalog.CreateDefault(), () => DateTimeOffset.Now)
    {
    }

    public CleanupPreviewService(
        IReadOnlyList<CleanupZoneDefinition> zones,
        Func<DateTimeOffset>? now = null,
        CleanupSafetyClassifier? safetyClassifier = null,
        IRecycleBinService? recycleBinService = null)
    {
        _zones = zones.OrderBy(zone => zone.DisplayOrder).ToList();
        _now = now ?? (() => DateTimeOffset.Now);
        _safetyClassifier = safetyClassifier ?? new CleanupSafetyClassifier();
        _recycleBinService = recycleBinService ?? new UnavailableRecycleBinService();
    }

    public IReadOnlyList<CleanupZoneDefinition> GetZones()
    {
        return _zones;
    }

    public CleanupPreview PreviewTemporaryFiles()
    {
        var previews = PreviewZones(null, CancellationToken.None);
        var targets = previews
            .Where(preview => preview.EligibleFileCount > 0 || preview.Errors.Count == 0)
            .Select(ToLegacyTarget)
            .ToList();

        return new CleanupPreview(DateTimeOffset.Now, targets);
    }

    public Task<IReadOnlyList<CleanupZonePreview>> PreviewAsync(
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => PreviewZones(progress, cancellationToken), cancellationToken);
    }

    private IReadOnlyList<CleanupZonePreview> PreviewZones(
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var previews = new List<CleanupZonePreview>();
        var count = _zones.Count;

        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var zone = _zones[index];
            Report(progress, zone.Id, "Analyse", index, count, $"Analyse de {zone.DisplayName}.");
            previews.Add(PreviewZone(zone, progress, index, count, cancellationToken));
        }

        Report(progress, null, "Terminé", count, count, "Prévisualisation terminée.");
        return previews;
    }

    private CleanupZonePreview PreviewZone(
        CleanupZoneDefinition zone,
        IProgress<CleanupProgress>? progress,
        int index,
        int count,
        CancellationToken cancellationToken)
    {
        var generatedAt = _now();
        var errors = new List<string>();
        var candidates = new List<CleanupCandidate>();

        if (zone.Id == CleanupZoneId.RecycleBin)
        {
            var state = _recycleBinService.Query();
            if (!state.EstimateAvailable && !string.IsNullOrWhiteSpace(state.ReadableError)) errors.Add(state.ReadableError);
            var itemCount = (int)Math.Clamp(state.ItemCount, 0, int.MaxValue);
            return new CleanupZonePreview(zone, generatedAt, itemCount, itemCount, state.SizeBytes, 0, candidates, errors);
        }

        if (SystemCleanupZones.Handles(zone.Id) && zone.IsExecutable)
            return PreviewSystemZone(zone, generatedAt, cancellationToken);

        if (string.IsNullOrWhiteSpace(zone.RootPath))
        {
            errors.Add("Zone indisponible.");
            return CreatePreview(zone, generatedAt, candidates, errors);
        }

        if (!zone.IsExecutable)
        {
            // Detection-only zones are intentionally not enumerated. Some of them are broad or
            // require Windows service coordination; showing information must never become a deep scan.
            return CreatePreview(zone, generatedAt, candidates, errors);
        }

        if (!DirectoryExists(zone.RootPath, errors))
        {
            return CreatePreview(zone, generatedAt, candidates, errors);
        }

        if (CleanupPathGuard.HasReparsePointAtPath(zone.RootPath))
        {
            errors.Add("Zone refusée : point de réanalyse détecté.");
            return CreatePreview(zone, generatedAt, candidates, errors);
        }

        foreach (var filePath in SafeEnumerateFiles(zone, errors, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            candidates.Add(ReadCandidate(zone, filePath, generatedAt));
            if (candidates.Count % 1000 == 0)
                Report(progress, zone.Id, "Analyse", index, count, $"Analyse de {zone.DisplayName} : {candidates.Count} fichiers lus.");
        }

        return CreatePreview(zone, generatedAt, candidates, errors);
    }

    private static CleanupZonePreview PreviewSystemZone(CleanupZoneDefinition zone, DateTimeOffset generatedAt,
        CancellationToken cancellationToken)
    {
        if (zone.Id == CleanupZoneId.WindowsComponentStore)
            return new(zone, generatedAt, 1, 1, 0, 0, [], []);

        var pending = new Stack<string>();
        pending.Push(zone.RootPath);
        var partial = false;
        var count = 0;
        long bytes = 0;
        while (pending.TryPop(out var path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var attributes = File.GetAttributes(path);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        pending.Push(entry);
                    }
                }
                else if (path != zone.RootPath)
                {
                    bytes += new FileInfo(path).Length;
                    count++;
                }
            }
            catch (IOException ex) when (path == zone.RootPath && count == 0 && pending.Count == 0 &&
                ex is DirectoryNotFoundException or FileNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                partial = true;
            }
        }
        var eligible = partial ? Math.Max(1, count) : count;
        return new(zone, generatedAt, eligible, eligible, bytes, 0, [], partial
            ? ["Taille estimée partielle : certains fichiers ne sont lisibles qu'avec les droits administrateur."] : []);
    }

    private CleanupCandidate ReadCandidate(
        CleanupZoneDefinition zone,
        string filePath,
        DateTimeOffset generatedAt)
    {
        if (!CleanupPathGuard.TryValidateContainedFile(filePath, zone.RootPath, out var fullPath, out var reason))
        {
            return CreateExcludedCandidate(zone, filePath, reason);
        }

        if (!_safetyClassifier.CanDeleteCandidate(zone, fullPath, out reason))
        {
            return CreateExcludedCandidate(zone, fullPath, reason);
        }

        try
        {
            var fileInfo = new FileInfo(fullPath);
            var lastWrite = ToUtcOffset(fileInfo.LastWriteTimeUtc);
            var isOldEnough = generatedAt - lastWrite >= zone.MinimumAge;
            var exclusion = isOldEnough ? null : "Fichier récent.";

            return new CleanupCandidate(
                zone.Id,
                fullPath,
                MakeLogicalPath(fullPath, zone.RootPath),
                Math.Max(0, fileInfo.Length),
                lastWrite,
                isOldEnough,
                exclusion) { Group = zone.Group };
        }
        catch
        {
            return CreateExcludedCandidate(zone, filePath, "Lecture du fichier impossible.");
        }
    }

    private CleanupCandidate CreateExcludedCandidate(
        CleanupZoneDefinition zone,
        string filePath,
        string reason)
    {
        return new CleanupCandidate(
            zone.Id,
            filePath,
            MakeLogicalPath(filePath, zone.RootPath),
            0,
            DateTimeOffset.MinValue,
            false,
            reason) { Group = zone.Group };
    }

    private static CleanupZonePreview CreatePreview(
        CleanupZoneDefinition zone,
        DateTimeOffset generatedAt,
        IReadOnlyList<CleanupCandidate> candidates,
        IReadOnlyList<string> errors)
    {
        var eligible = candidates.Where(candidate => candidate.IsEligible).ToList();

        return new CleanupZonePreview(
            zone,
            generatedAt,
            candidates.Count,
            eligible.Count,
            eligible.Sum(candidate => candidate.SizeBytes),
            candidates.Count - eligible.Count,
            candidates,
            errors.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static IEnumerable<string> SafeEnumerateFiles(
        CleanupZoneDefinition zone,
        ICollection<string> errors,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(zone.RootPath);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();

            foreach (var file in GetFiles(current, zone, errors))
            {
                yield return file;
            }

            foreach (var child in GetDirectories(current, zone, errors))
            {
                if (CleanupPathGuard.HasReparsePointAtPath(child))
                {
                    errors.Add("Sous-dossier refusé : point de réanalyse détecté.");
                    continue;
                }

                pending.Push(child);
            }
        }
    }

    private static IReadOnlyList<string> GetFiles(
        string directoryPath,
        CleanupZoneDefinition zone,
        ICollection<string> errors)
    {
        try
        {
            return Directory.GetFiles(directoryPath);
        }
        catch
        {
            errors.Add($"Lecture partielle de {zone.DisplayName}.");
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyList<string> GetDirectories(
        string directoryPath,
        CleanupZoneDefinition zone,
        ICollection<string> errors)
    {
        try
        {
            return Directory.GetDirectories(directoryPath);
        }
        catch
        {
            errors.Add($"Lecture partielle de {zone.DisplayName}.");
            return Array.Empty<string>();
        }
    }

    private static bool DirectoryExists(string directoryPath, ICollection<string> errors)
    {
        try
        {
            return Directory.Exists(directoryPath);
        }
        catch
        {
            errors.Add("Zone inaccessible.");
            return false;
        }
    }

    private static CleanupTarget ToLegacyTarget(CleanupZonePreview preview)
    {
        return new CleanupTarget(
            preview.Definition.DisplayName,
            preview.Definition.RootPath,
            preview.EligibleBytes,
            preview.EligibleFileCount,
            RiskLabel(preview.Definition.RiskLevel));
    }

    private static string MakeLogicalPath(string filePath, string rootPath)
    {
        try
        {
            var relative = Path.GetRelativePath(rootPath, filePath);
            return relative == "." ? "[racine]" : relative;
        }
        catch
        {
            return Path.GetFileName(filePath);
        }
    }

    private static DateTimeOffset ToUtcOffset(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private static string RiskLabel(CleanupRiskLevel level)
    {
        return level switch
        {
            CleanupRiskLevel.Low => "Faible",
            CleanupRiskLevel.Medium => "Moyen",
            _ => FrenchDisplayLabels.High
        };
    }

    private static void Report(
        IProgress<CleanupProgress>? progress,
        CleanupZoneId? zoneId,
        string step,
        int current,
        int total,
        string message)
    {
        var percent = total == 0 ? 0 : (int)Math.Round(current * 100d / total);
        progress?.Report(new CleanupProgress(zoneId, step, percent, message));
    }
}
