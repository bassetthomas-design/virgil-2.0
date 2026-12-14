using Virgil.Core.Actions;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Virgil.Contracts;

namespace Virgil.Core.Cleanup;

public sealed class CleanupExecutionService : ICleanupExecutionService
{
    public static readonly TimeSpan PreviewValidity = TimeSpan.FromMinutes(10);

    private readonly Func<DateTimeOffset> _now;
    private readonly IConfirmedPlanGate _gate;
    private readonly IRecycleBinService _recycleBinService;
    private readonly CleanupSafetyClassifier _safetyClassifier;

    private readonly PersonalFolderPolicy? _personal;
    private readonly ICleanupDisk _disk;
    private readonly ISystemCleanupService? _systemCleanup;

    public CleanupExecutionService(
        ICleanupDisk disk,
        IConfirmedPlanGate gate,
        Func<DateTimeOffset>? now = null,
        IRecycleBinService? recycleBinService = null,
        CleanupSafetyClassifier? safetyClassifier = null,
        PersonalFolderPolicy? personal = null,
        ISystemCleanupService? systemCleanup = null)
    {
        _disk = disk;
        _personal = personal;
        _systemCleanup = systemCleanup;
        _gate = gate;
        _now = now ?? (() => DateTimeOffset.Now);
        _recycleBinService = recycleBinService ?? disk.RecycleBin;
        _safetyClassifier = safetyClassifier ?? new CleanupSafetyClassifier();
    }

    public Task<CleanupStepResult> ExecuteZoneAsync(
        CleanupZonePreview preview,
        ConfirmedPlan? plan,
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => ExecuteZone(preview, plan, progress, cancellationToken), CancellationToken.None);
    }

    public Task<CleanupSelectionResult> ExecuteSelectionAsync(IReadOnlyList<CleanupZonePreview> selection, ConfirmedPlan? plan,
        IProgress<CleanupProgress>? progress, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var snapshot = selection.Select(CleanupMaintenanceSnapshot.Copy).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.Length == 0 || snapshot.Any(p => !p.Definition.IsExecutable ||
            p.Definition.Classification is not (CleanupClassification.Cleanable or CleanupClassification.AdvancedCleanable) ||
            _now() - p.GeneratedAt > PreviewValidity || p.GeneratedAt > _now().AddMinutes(1)))
            return CleanupSelectionResult.Refused("Sélection absente, non exécutable ou expirée.");
        // Recalculer le caractère personnel avant la porte : un dossier redirigé change le hash et impose un nouveau scan.
        if (_personal is not null && snapshot.Any(p =>
            _personal.Apply(p).Definition.IsPersonalFolder != p.Definition.IsPersonalFolder))
            return CleanupSelectionResult.Refused("Dossier personnel modifié : relancez l'analyse.");
        var validation = _gate.TryConsume(plan, CleanupSelectionAction.CreatePreview(snapshot));
        if (!validation.IsAccepted) return CleanupSelectionResult.Refused(validation.Message);
        var results = new List<CleanupStepResult>();
        foreach (var zone in snapshot)
        {
            results.Add(cancellationToken.IsCancellationRequested ? CancelZone(zone)
                : await ExecuteConfirmedZone(zone, progress, cancellationToken).ConfigureAwait(false));
        }
        return new CleanupSelectionResult(results, null);
    }, CancellationToken.None);

    public CleanupStepResult SkipZone(CleanupZonePreview preview)
    {
        return new CleanupStepResult(
            preview.Definition,
            CleanupStepStatus.Skipped,
            0,
            0,
            preview.EligibleFileCount,
            0,
            TimeSpan.Zero,
            Array.Empty<string>());
    }

    public CleanupStepResult CancelZone(CleanupZonePreview preview)
    {
        return new CleanupStepResult(
            preview.Definition,
            CleanupStepStatus.Cancelled,
            0,
            0,
            preview.EligibleFileCount,
            0,
            TimeSpan.Zero,
            Array.Empty<string>());
    }

    public CleanupSessionReport CreateReport(
        DateTimeOffset startedAt,
        IReadOnlyList<CleanupStepResult> results,
        IReadOnlyList<string> errors)
    {
        var finishedAt = _now();
        return new CleanupSessionReport(
            startedAt,
            finishedAt,
            finishedAt - startedAt,
            results,
            errors.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private async Task<CleanupStepResult> ExecuteZone(
        CleanupZonePreview preview,
        ConfirmedPlan? plan,
        IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        if (cancellationToken.IsCancellationRequested)
            return CancelZone(preview);

        if (!preview.Definition.IsExecutable ||
            preview.Definition.Classification is not (CleanupClassification.Cleanable or CleanupClassification.AdvancedCleanable))
        {
            stopwatch.Stop();
            return new CleanupStepResult(
                preview.Definition,
                CleanupStepStatus.Skipped,
                0,
                0,
                preview.EligibleFileCount,
                0,
                stopwatch.Elapsed,
                new[] { "Zone en information seulement : aucune suppression exécutée." });
        }

        if (_now() - preview.GeneratedAt > PreviewValidity)
        {
            return CreateExpiredResult(preview, stopwatch.Elapsed);
        }

        if (_personal is not null && _personal.Apply(preview).Definition.IsPersonalFolder != preview.Definition.IsPersonalFolder)
            return CancelZone(preview) with { RefusalReason = "Dossier personnel modifié : relancez l'analyse." };
        var validation = _gate.TryConsume(plan, CleanupActionPreviewFactory.Create(preview));
        if (!validation.IsAccepted)
            return CancelZone(preview) with
            {
                Errors = new[] { "Nettoyage annulé.\n" + validation.Message },
                RefusalReason = validation.Message
            };

        return await ExecuteConfirmedZone(preview, progress, cancellationToken).ConfigureAwait(false);
    }

    // Accessible uniquement après consommation de la porte, par zone ou par sélection complète.
    private async Task<CleanupStepResult> ExecuteConfirmedZone(CleanupZonePreview preview, IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var errors = new List<string>();
        var deletedFiles = 0;
        var deletedBytes = 0L;
        var skippedFiles = 0;
        var errorFiles = 0;
        var status = CleanupStepStatus.Completed;
        if (cancellationToken.IsCancellationRequested) return CancelZone(preview);
        if (_now() - preview.GeneratedAt > PreviewValidity) return CreateExpiredResult(preview, stopwatch.Elapsed);

        if (preview.Definition.Id == CleanupZoneId.RecycleBin)
        {
            var recycleResult = _recycleBinService.Empty();
            stopwatch.Stop();
            return new CleanupStepResult(
                preview.Definition,
                recycleResult.Success ? CleanupStepStatus.Completed : CleanupStepStatus.Failed,
                (int)Math.Clamp(recycleResult.ItemCount, 0, int.MaxValue),
                recycleResult.FreedBytes,
                0,
                recycleResult.Success ? 0 : 1,
                stopwatch.Elapsed,
                string.IsNullOrWhiteSpace(recycleResult.ReadableError) ? Array.Empty<string>() : new[] { recycleResult.ReadableError });
        }

        if (SystemCleanupZones.Handles(preview.Definition.Id))
        {
            if (_systemCleanup is null)
                return new(preview.Definition, CleanupStepStatus.Failed, 0, 0, 0, 1, stopwatch.Elapsed,
                    ["Nettoyage Windows indisponible : service système non configuré."]);

            var system = await _systemCleanup.RunAsync(preview.Definition.Id, cancellationToken).ConfigureAwait(false);
            if (system.DeletedFiles is int files)
            {
                var bytes = system.DeletedBytes ?? 0;
                var counted = $"{CleanupDeletionSummary.Files(files)} ({ScanRules.FormatBytes(bytes)} libérés).";
                if (system.FreeBytesBefore is long initial && system.FreeBytesAfter is long final)
                    counted += $" Espace libre avant : {ScanRules.FormatBytes(initial)}, après : {ScanRules.FormatBytes(final)}.";
                return new(preview.Definition, system.Status, files, bytes, 0, system.Errors.Count, stopwatch.Elapsed, system.Errors)
                    { SpaceSummary = counted };
            }

            long freed = 0;
            var summary = "Espace libéré non mesuré : espace libre du disque système indisponible.";
            if (system.FreeBytesBefore is long before && system.FreeBytesAfter is long after)
            {
                freed = Math.Max(0, after - before);
                summary = $"Espace libéré : {ScanRules.FormatBytes(freed)} (espace libre avant : {ScanRules.FormatBytes(before)}, après : {ScanRules.FormatBytes(after)}).";
            }
            return new(preview.Definition, system.Status, 0, freed, 0, system.Errors.Count, stopwatch.Elapsed, system.Errors)
                { SpaceSummary = summary, FileCountUnavailable = true };
        }

        var items = new List<CleanupItemOutcome>();
        var eligible = preview.Candidates.Where(candidate => candidate.IsEligible).ToList();
        Report(progress, preview.Definition.Id, "Suppression", 0, eligible.Count, preview.Definition.DisplayName);

        for (var index = 0; index < eligible.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                status = CleanupStepStatus.Cancelled;
                skippedFiles += eligible.Count - index;
                items.AddRange(eligible.Skip(index).Select(candidate => new CleanupItemOutcome(
                    candidate.FullPath, CleanupItemResult.Skipped, "Nettoyage annulé.", null, 0)));
                break;
            }

            var candidate = eligible[index];
            var result = TryDeleteCandidate(preview.Definition, candidate);
            items.Add(new(candidate.FullPath, result.Outcome, result.Reason, result.Code, result.Bytes));
            deletedFiles += result.Deleted ? 1 : 0;
            deletedBytes += result.Deleted ? result.Bytes : 0;
            skippedFiles += result.Skipped ? 1 : 0;
            errorFiles += result.Failed ? 1 : 0;

            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                errors.Add(result.Error);
            }

            Report(
                progress,
                preview.Definition.Id,
                "Suppression",
                index + 1,
                eligible.Count,
                preview.Definition.DisplayName,
                deletedFiles,
                deletedBytes,
                skippedFiles,
                errorFiles);
        }

        if (preview.Definition.Id == CleanupZoneId.SoftwareLeftovers && _personal is not null)
            RemoveEmptiedRemnantDirectories(preview.Definition, items, cancellationToken);
        stopwatch.Stop();

        if (status != CleanupStepStatus.Cancelled)
        {
            status = errorFiles > 0 ? CleanupStepStatus.PartialFailure : CleanupStepStatus.Completed;
        }

        Report(
            progress,
            preview.Definition.Id,
            "Terminé",
            eligible.Count,
            eligible.Count,
            preview.Definition.DisplayName,
            deletedFiles,
            deletedBytes,
            skippedFiles,
            errorFiles);

        return new CleanupStepResult(
            preview.Definition,
            status,
            deletedFiles,
            deletedBytes,
            skippedFiles,
            errorFiles,
            stopwatch.Elapsed,
            errors.Distinct(StringComparer.OrdinalIgnoreCase).ToList()) { Items = items.AsReadOnly() };
    }

    private void RemoveEmptiedRemnantDirectories(CleanupZoneDefinition zone, List<CleanupItemOutcome> items,
        CancellationToken cancellationToken)
    {
        // Parcourir uniquement les ancêtres des fichiers effectivement supprimés par ce plan.
        var directories = new Dictionary<string, CleanupZoneDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.Where(item => item is { Result: CleanupItemResult.Deleted }))
        {
            var remnant = zone.RemnantZones.Count == 0 ? zone : CleanupRemnantResolver.Resolve(zone, item.Path);
            if (remnant is null || !HasValidatedRoot(remnant)) continue;

            for (var directory = Path.GetDirectoryName(item.Path); directory is not null &&
                CleanupPathGuard.IsStrictlyUnderRoot(directory, remnant.RootPath); directory = Path.GetDirectoryName(directory))
                directories.TryAdd(directory, remnant);

            directories.TryAdd(remnant.RootPath, remnant);
        }

        foreach (var (directory, remnant) in directories.OrderByDescending(entry => entry.Key.Length))
        {
            if (cancellationToken.IsCancellationRequested) return;
            try
            {
                var isRoot = string.Equals(directory, remnant.RootPath, StringComparison.OrdinalIgnoreCase);
                if (!HasValidatedRoot(remnant) || CleanupPathGuard.HasReparsePointAtPath(directory) ||
                    (!isRoot && (!_safetyClassifier.CanDeleteEmptyDirectory(remnant, directory) ||
                        CleanupPathGuard.ContainsReparsePoint(directory, remnant.RootPath))) ||
                    !_personal!.CanQuarantine(remnant, directory))
                {
                    items.Add(new(directory, CleanupItemResult.Skipped, "Dossier protégé ou hors racine validée.", null, 0));
                    continue;
                }

                if (_disk.HasEntries(directory))
                {
                    items.Add(new(directory, CleanupItemResult.Skipped, "Dossier non vide.", null, 0));
                    continue;
                }

                _disk.DeleteEmptyDirectory(directory);
                items.Add(new(directory, CleanupItemResult.Deleted, null, null, 0));
            }
            catch (Exception exception)
            {
                var reason = exception is UnauthorizedAccessException
                    ? "Suppression du dossier impossible : droits administrateur ou fichier en lecture seule."
                    : "Suppression du dossier impossible.";
                items.Add(new(directory, CleanupItemResult.Failed, reason, FailureCode(exception), 0));
            }
        }
    }

    private static bool HasValidatedRoot(CleanupZoneDefinition zone) =>
        zone.ValidatedRemnantRoot is not null && zone.RemnantAllowedRoot is { } allowed &&
        string.Equals(zone.RootPath, zone.ValidatedRemnantRoot, StringComparison.OrdinalIgnoreCase) &&
        CleanupPathGuard.IsStrictlyUnderRoot(zone.RootPath, allowed) &&
        !CleanupPathGuard.ContainsReparsePoint(zone.RootPath, allowed);

    private CandidateDeleteResult TryDeleteCandidate(
        CleanupZoneDefinition zone,
        CleanupCandidate candidate)
    {
        if (zone.RemnantZones.Count > 0)
        {
            var resolved = CleanupRemnantResolver.Resolve(zone, candidate.FullPath);
            if (resolved is null) return CandidateDeleteResult.SkippedFile("Racine du reste absente ou ambiguë.");
            zone = resolved;
        }
        if (_personal is not null && !_personal.CanQuarantine(zone, candidate.FullPath))
            return CandidateDeleteResult.SkippedFile("Dossier personnel : fichier hors d'un reste identifié.");
        if (zone.Id == CleanupZoneId.SoftwareLeftovers &&
            (zone.ValidatedRemnantRoot is null || zone.RemnantAllowedRoot is null ||
             !string.Equals(zone.RootPath, zone.ValidatedRemnantRoot, StringComparison.OrdinalIgnoreCase) ||
             !CleanupPathGuard.IsStrictlyUnderRoot(zone.RootPath, zone.RemnantAllowedRoot) ||
             CleanupPathGuard.ContainsReparsePoint(zone.RootPath, zone.RemnantAllowedRoot)))
            return CandidateDeleteResult.SkippedFile("Racine du reste non validée.");
        if (!_safetyClassifier.CanDeleteCandidate(zone, candidate.FullPath, out var safetyReason))
        {
            return CandidateDeleteResult.SkippedFile(safetyReason);
        }

        if (!CleanupPathGuard.TryValidateContainedFile(candidate.FullPath, zone.RootPath, out var fullPath, out var reason))
        {
            return CandidateDeleteResult.SkippedFile(reason);
        }

        if (!IsStillEligible(fullPath, zone, out var bytes, out reason))
        {
            return CandidateDeleteResult.SkippedFile(reason);
        }

        try
        {
            _disk.DeleteFile(fullPath);
            return CandidateDeleteResult.DeletedFile(bytes);
        }
        catch (Exception exception)
        {
            return CandidateDeleteResult.FailedFile(
                $"Suppression impossible (fichier verrouillé, en lecture seule ou droits insuffisants) : {candidate.LogicalPath}.",
                exception);
        }
    }

    private bool IsStillEligible(
        string fullPath,
        CleanupZoneDefinition zone,
        out long bytes,
        out string reason)
    {
        bytes = 0;
        reason = string.Empty;

        try
        {
            var fileInfo = _disk.ReadFile(fullPath);
            var lastWrite = fileInfo.LastWriteTimeUtc;

            if (zone.Id == CleanupZoneId.OldDownloads &&
                !AdditionalCleanupScanner.IsOldOrLarge(new(fullPath, fileInfo.Length, lastWrite), _now()))
            {
                reason = "Téléchargement devenu inéligible.";
                return false;
            }
            if (_now() - lastWrite < zone.MinimumAge)
            {
                reason = "Fichier devenu récent.";
                return false;
            }

            bytes = Math.Max(0, fileInfo.Length);
            return true;
        }
        catch
        {
            reason = "Lecture du fichier impossible.";
            return false;
        }
    }

    private static CleanupStepResult CreateExpiredResult(
        CleanupZonePreview preview,
        TimeSpan duration)
    {
        return new CleanupStepResult(
            preview.Definition,
            CleanupStepStatus.Expired,
            0,
            0,
            preview.EligibleFileCount,
            0,
            duration,
            new[] { "Prévisualisation expirée. Relancer l'analyse." })
        {
            RefusalReason = "Prévisualisation expirée. Relancer l'analyse."
        };
    }

    private static void Report(
        IProgress<CleanupProgress>? progress,
        CleanupZoneId zoneId,
        string step,
        int current,
        int total,
        string displayName,
        int deletedFiles = 0,
        long deletedBytes = 0,
        int skippedFiles = 0,
        int errorFiles = 0)
    {
        var percent = total == 0 ? 100 : (int)Math.Round(current * 100d / total);
        progress?.Report(new CleanupProgress(
            zoneId,
            step,
            percent,
            displayName,
            current,
            total,
            deletedFiles,
            deletedBytes,
            skippedFiles,
            errorFiles));
    }

    private static string FailureCode(Exception exception) =>
        $"{exception.GetType().Name} (0x{exception.HResult:X8})";

    private sealed record CandidateDeleteResult(
        CleanupItemResult Outcome, long Bytes, string? Error, string? Reason, string? Code)
    {
        public bool Deleted => Outcome == CleanupItemResult.Deleted;
        public bool Skipped => Outcome == CleanupItemResult.Skipped;
        public bool Failed => Outcome == CleanupItemResult.Failed;

        public static CandidateDeleteResult DeletedFile(long bytes) =>
            new(CleanupItemResult.Deleted, bytes, null, null, null);

        public static CandidateDeleteResult SkippedFile(string reason) =>
            new(CleanupItemResult.Skipped, 0, null, reason, null);

        public static CandidateDeleteResult FailedFile(string error, Exception exception) =>
            new(CleanupItemResult.Failed, 0, error, exception is UnauthorizedAccessException
                ? "Suppression impossible : droits administrateur ou fichier en lecture seule."
                : "Suppression impossible (fichier verrouillé, en lecture seule ou droits insuffisants).", FailureCode(exception));
    }
}
