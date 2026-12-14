using Virgil.Contracts;

namespace Virgil.Core.Cleanup;

public static class CleanupDeletionSummary
{
    public static string Files(int count) => count == 1
        ? "1 fichier supprimé définitivement"
        : $"{count} fichiers supprimés définitivement";

    public static string Zone(CleanupStepResult result) =>
        $"{Files(result.DeletedFiles)} ({ScanRules.FormatBytes(result.DeletedBytes)} libérés)";

    public static int FileCount(CleanupSessionReport report) =>
        report.Results.Where(result => result.Zone.Id != CleanupZoneId.RecycleBin && !result.FileCountUnavailable).Sum(result => result.DeletedFiles);

    public static long FileBytes(CleanupSessionReport report) =>
        report.Results.Where(result => result.Zone.Id != CleanupZoneId.RecycleBin && !result.FileCountUnavailable).Sum(result => result.DeletedBytes);

    public static long UncountedBytes(CleanupSessionReport report) =>
        report.Results.Where(result => result.FileCountUnavailable).Sum(result => result.DeletedBytes);

    public static string Totals(CleanupSessionReport report)
    {
        var counted = $"{Files(FileCount(report))} ({ScanRules.FormatBytes(FileBytes(report))} libérés)";
        var other = UncountedBytes(report);
        return other > 0
            ? $"{counted}, outils Windows : {ScanRules.FormatBytes(other)} libérés (nombre de fichiers non communiqué)"
            : counted;
    }

    public static int RecycleCount(CleanupSessionReport report) =>
        report.Results.Where(result => result.Zone.Id == CleanupZoneId.RecycleBin).Sum(result => result.DeletedFiles);

    public static long RecycleBytes(CleanupSessionReport report) =>
        report.Results.Where(result => result.Zone.Id == CleanupZoneId.RecycleBin).Sum(result => result.DeletedBytes);
}
