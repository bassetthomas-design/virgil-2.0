namespace Virgil.Core.LocalAi;

/// <summary>
/// Storage and physical memory information supplied by the platform probe.
/// </summary>
/// <param name="FolderReachable">Whether the directory and its drive can be accessed.</param>
/// <param name="FileSystem">Reported drive format, or null if unavailable.</param>
/// <param name="FreeBytes">Bytes available on the drive, or null if unavailable.</param>
/// <param name="TotalRamBytes">Total physical memory in bytes, or null if unavailable.</param>
/// <param name="DriveRoot">Drive containing the model folder.</param>
/// <param name="IsRemovableDrive">Whether the drive is removable.</param>
public sealed record LocalAiStorageFacts(
    bool FolderReachable,
    string? FileSystem,
    long? FreeBytes,
    ulong? TotalRamBytes,
    string? DriveRoot = null,
    bool IsRemovableDrive = false);

/// <summary>
/// Outcome of the storage checks for the model directory.
/// </summary>
public enum LocalAiPrecheckStatus
{
    Ready,
    FolderUnavailable,
    Fat32,
    NotEnoughSpace
}

/// <summary>
/// Activation decision with its storage message and independent memory advisory.
/// </summary>
/// <param name="Status">Outcome of the storage checks.</param>
/// <param name="CanActivate">Whether the storage requirements are met.</param>
/// <param name="Message">Explanation of the storage outcome.</param>
/// <param name="RamWarning">Optional warning about physical memory.</param>
public sealed record LocalAiPrecheckResult(
    LocalAiPrecheckStatus Status,
    bool CanActivate,
    string Message,
    string? RamWarning);

public static class LocalAiPrecheck
{
    public const string FolderUnavailable =
        "Dossier ou lecteur introuvable. Vérifiez que la clé USB ou le disque est bien branché.";

    public const string Fat32 =
        "Ce lecteur est en FAT32 : il refuse les fichiers de plus de 4 Go. Choisissez un dossier sur un lecteur NTFS ou exFAT.";

    public const string NotEnoughSpace =
        "Espace libre insuffisant : il faut au moins 6 Go libres sur ce lecteur.";

    public const string Ready =
        "Le dossier convient au module IA local.";

    public const string LowRam =
        "Votre PC dispose de moins de 16 Go de mémoire vive : le module IA risque d’être lent. Vous pouvez tout de même l’activer.";

    public const string RamUnknown =
        "Mémoire vive inconnue : le module IA reste activable.";

    /// <summary>
    /// Evaluates storage requirements and physical memory from the supplied facts.
    /// </summary>
    public static LocalAiPrecheckResult Evaluate(LocalAiStorageFacts facts)
    {
        var ramWarning = facts.TotalRamBytes switch
        {
            null => RamUnknown,
            < LocalAiPins.RecommendedRamBytes => LowRam,
            _ => null
        };

        if (!facts.FolderReachable)
        {
            return new LocalAiPrecheckResult(
                LocalAiPrecheckStatus.FolderUnavailable,
                CanActivate: false,
                Message: FolderUnavailable,
                RamWarning: ramWarning);
        }

        if (string.Equals(facts.FileSystem, "FAT32", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(facts.FileSystem, "FAT", StringComparison.OrdinalIgnoreCase))
        {
            return new LocalAiPrecheckResult(
                LocalAiPrecheckStatus.Fat32,
                CanActivate: false,
                Message: Fat32,
                RamWarning: ramWarning);
        }

        if (facts.FreeBytes is null or < LocalAiPins.MinimumFreeBytes)
        {
            return new LocalAiPrecheckResult(
                LocalAiPrecheckStatus.NotEnoughSpace,
                CanActivate: false,
                Message: NotEnoughSpace,
                RamWarning: ramWarning);
        }

        return new LocalAiPrecheckResult(
            LocalAiPrecheckStatus.Ready,
            CanActivate: true,
            Message: Ready,
            RamWarning: ramWarning);
    }
}
