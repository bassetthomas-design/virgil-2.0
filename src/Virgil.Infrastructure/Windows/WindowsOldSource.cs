using Virgil.Contracts;
using Virgil.Core.Cleanup;

namespace Virgil.Infrastructure.Windows;

public sealed class WindowsOldSource(string? detectionRoot = null) : IWindowsOldSource
{
    public CleanupZonePreview? Read(CancellationToken cancellationToken)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var root = detectionRoot ?? Path.Combine(Path.GetPathRoot(windows) ?? throw new IOException("Volume Windows indisponible."), "Windows.old");
        if (!Directory.Exists(root)) return null;
        IReadOnlyList<FootprintFile> files;
        var errors = new List<string>();
        try { files = SoftwareFootprintSource.ReadFiles(root, cancellationToken); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            files = [];
            errors.Add("Windows.old détecté, taille indisponible : lecture refusée ou incomplète. Utilisez les outils Windows.");
        }
        var zone = new CleanupZoneDefinition(CleanupZoneId.WindowsOld, "Windows.old",
            $"Ancienne installation Windows détectée : {files.Sum(f => f.SizeBytes)} octets, {files.Count} fichiers{(errors.Count > 0 ? " (taille indisponible)" : "")}. Suppression par les outils Windows, jamais incluse dans « Tout sélectionner ».",
            root, TimeSpan.Zero, CleanupRiskLevel.Medium, "Suppression définitive : retour à la version précédente de Windows impossible ensuite.",
            "Suppression de Windows.old par l'outil Windows de nettoyage de disque.", "Windows actuel, ses fichiers personnels actuels et ses applications installées ne sont pas touchés. Les fichiers restés dans Windows.old\\Users (ancienne installation) seront définitivement supprimés.", 300)
        { Classification = CleanupClassification.AdvancedCleanable, IsExecutable = files.Count > 0,
            RequiresElevation = true, RequiresReinforcedConfirmation = true };
        return new(zone, DateTimeOffset.UtcNow, files.Count, files.Count, files.Sum(f => f.SizeBytes), 0, [], errors);
    }
}
