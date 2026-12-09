using Virgil.Contracts;

namespace Virgil.Core.Cleanup;

public static class CleanupZoneCatalog
{
    public static IReadOnlyList<CleanupZoneDefinition> CreateDefault()
    {
        var local = Folder(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Folder(Environment.SpecialFolder.ApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        return new[]
        {
            Zone(CleanupZoneId.UserTemporaryFiles, "TEMP utilisateur", "Fichiers temporaires anciens du profil utilisateur.", SafeTemp(), 24, CleanupRiskLevel.Low, 10),
            Zone(CleanupZoneId.WindowsTemporaryFiles, "TEMP Windows", "Contenu temporaire Windows ancien. Le dossier racine n'est jamais supprimé.", Path.Combine(windows, "Temp"), 48, CleanupRiskLevel.Medium, 20) with { RequiresElevation = true },
            Zone(CleanupZoneId.WindowsThumbnailCache, "Miniatures Windows", "Bases de miniatures (thumbcache) recréées par Windows.", Path.Combine(local, "Microsoft", "Windows", "Explorer"), 168, CleanupRiskLevel.Low, 30) with { AllowedExtensions = new[] { ".db" } },
            Zone(CleanupZoneId.DirectXShaderCache, "Cache DirectX", "Shaders temporaires recréés par les applications graphiques.", Path.Combine(local, "D3DSCache"), 168, CleanupRiskLevel.Low, 40),
            Zone(CleanupZoneId.UserCrashDumps, "Crash dumps anciens", "Dumps utilisateur anciens utiles seulement au diagnostic.", Path.Combine(local, "CrashDumps"), 168, CleanupRiskLevel.Medium, 50) with { AllowedExtensions = new[] { ".dmp", ".mdmp", ".tmp" } },
            Zone(CleanupZoneId.WindowsErrorReports, "Rapports d'erreur Windows", "Archives WER anciennes du profil utilisateur.", Path.Combine(local, "Microsoft", "Windows", "WER", "ReportArchive"), 336, CleanupRiskLevel.Medium, 60),
            Zone(CleanupZoneId.TechnicalLogs, "Logs techniques anciens", "Journaux non critiques d'applications connues.", Path.Combine(local, "Battle.net", "Logs"), 720, CleanupRiskLevel.Medium, 70) with { AllowedExtensions = new[] { ".log", ".txt" } },
            Zone(CleanupZoneId.BattleNetCache, "Cache Battle.net", "Cache utilisateur Battle.net clairement identifié.", Path.Combine(local, "Battle.net", "Cache"), 168, CleanupRiskLevel.Low, 80),
            Zone(CleanupZoneId.VisualStudioCache, "Cache Visual Studio", "Cache de composants et télémétrie recréable.", Path.Combine(local, "Microsoft", "VisualStudio", "ComponentModelCache"), 168, CleanupRiskLevel.Low, 90),
            Zone(CleanupZoneId.InternetCache, "Cache Internet Windows", "Cache INetCache du profil utilisateur.", Path.Combine(local, "Microsoft", "Windows", "INetCache"), 168, CleanupRiskLevel.Low, 100),

            Advanced(CleanupZoneId.RecycleBin, "Corbeille", "Fichiers placés volontairement dans la corbeille. Ils ne seront plus récupérables depuis Windows.", "::{RecycleBin}", 0, 200, executable: true),
            Advanced(CleanupZoneId.WindowsUpdateCache, "Cache Windows Update", "Fichiers de mises à jour déjà téléchargés par Windows Update. Virgil arrête Windows Update et BITS, vide le dossier Download, puis les relance.", Path.Combine(windows, "SoftwareDistribution", "Download"), 0, 210, executable: true, elevation: true),
            Advanced(CleanupZoneId.DeliveryOptimizationCache, "Cache Delivery Optimization", "Cache de distribution des mises à jour Windows. L'outil officiel de Windows permet de le vider.", Path.Combine(programData, "Microsoft", "Windows", "DeliveryOptimization", "Cache"), 0, 220, executable: true, elevation: true),
            Advanced(CleanupZoneId.WindowsComponentStore, "Anciennes mises à jour Windows (composants)", "Anciennes versions de composants remplacées par des mises à jour, nettoyées par l'outil officiel de Windows (DISM). Les mises à jour installées restent désinstallables.", Path.Combine(windows, "WinSxS"), 0, 225, executable: true, elevation: true),
            Advanced(CleanupZoneId.MicrosoftStoreCache, "Cache Microsoft Store", "Détection uniquement : aucune suppression destructive sans API fiable.", Path.Combine(local, "Packages"), 168, 230, executable: false),
            Browser(CleanupZoneId.BrowserEdgeCache, "Cache Edge", Path.Combine(local, "Microsoft", "Edge", "User Data", "Default", "Cache"), 240),
            Browser(CleanupZoneId.BrowserChromeCache, "Cache Chrome", Path.Combine(local, "Google", "Chrome", "User Data", "Default", "Cache"), 250),
            Browser(CleanupZoneId.BrowserFirefoxCache, "Cache Firefox", Path.Combine(local, "Mozilla", "Firefox", "Profiles"), 260) with { RequiredPathFragments = new[] { "cache2\\", "startupCache\\", "thumbnails\\" } },
            Browser(CleanupZoneId.BrowserBraveCache, "Cache Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data", "Default", "Cache"), 270),
            Browser(CleanupZoneId.BrowserOperaCache, "Cache Opera", Path.Combine(roaming, "Opera Software", "Opera Stable", "Cache"), 280),
            Advanced(CleanupZoneId.InstallerTemporaryFiles, "Restes temporaires d'installation", "Fichiers d'installation temporaires clairement identifiés.", Path.Combine(SafeTemp(), "VirgilInstallerCache"), 168, 290, executable: true),
            Advanced(CleanupZoneId.WindowsOld, "Windows.old", "Ancienne installation Windows détectée. Suppression déléguée aux outils Windows.", Path.Combine(Path.GetPathRoot(windows) ?? "C:\\", "Windows.old"), 720, 300, executable: false, elevation: true),

            Information(CleanupZoneId.PrefetchInformation, "Prefetch", "Géré par Windows, nettoyage non recommandé en routine.", Path.Combine(windows, "Prefetch"), 400)
        };
    }

    private static CleanupZoneDefinition Zone(CleanupZoneId id, string name, string description, string root, int minimumAgeHours, CleanupRiskLevel risk, int order)
    {
        return new CleanupZoneDefinition(
            id, name, description, root, TimeSpan.FromHours(minimumAgeHours), risk,
            "Les fichiers récents, personnels, ambigus, verrouillés et points de réanalyse restent exclus.",
            "Suppression définitive des seuls fichiers techniques éligibles.",
            "La racine, les données personnelles, profils, applications, cookies, sessions et favoris.", order)
        {
            Classification = CleanupClassification.Cleanable
        };
    }

    private static CleanupZoneDefinition Advanced(CleanupZoneId id, string name, string description, string root, int minimumAgeHours, int order, bool executable, bool elevation = false)
    {
        return Zone(id, name, description, root, minimumAgeHours, CleanupRiskLevel.Medium, order) with
        {
            Classification = CleanupClassification.AdvancedCleanable,
            RequiresReinforcedConfirmation = true,
            IsExecutable = executable,
            RequiresElevation = elevation,
            Warning = executable
                ? "Confirmation renforcée obligatoire. Cette zone peut déconnecter des caches ou rendre des fichiers irrécupérables."
                : "Information seulement : aucune action destructive n'est exposée tant qu'une implémentation fiable n'est pas disponible."
        };
    }

    private static CleanupZoneDefinition Browser(CleanupZoneId id, string name, string root, int order)
    {
        return Advanced(id, name,
            "Cache navigateur uniquement. Mots de passe, favoris, historique, cookies, sessions, profils et extensions sont protégés.",
            root, 24, order, executable: true) with
        {
            ExcludedPathFragments = new[] { "Login Data", "Bookmarks", "History", "Cookies", "Sessions", "Extensions", "Web Data" }
        };
    }

    private static CleanupZoneDefinition Information(CleanupZoneId id, string name, string description, string root, int order)
    {
        return Zone(id, name, description, root, 0, CleanupRiskLevel.Low, order) with
        {
            Classification = CleanupClassification.InformationOnly,
            IsExecutable = false,
            Warning = "Information uniquement. Aucun nettoyage n'est proposé."
        };
    }

    private static string Folder(Environment.SpecialFolder folder)
    {
        try { return Environment.GetFolderPath(folder); }
        catch { return string.Empty; }
    }

    private static string SafeTemp()
    {
        try { return Path.GetTempPath(); }
        catch { return string.Empty; }
    }
}
