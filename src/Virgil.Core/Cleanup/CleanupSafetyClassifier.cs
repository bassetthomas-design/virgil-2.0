using Virgil.Contracts;

namespace Virgil.Core.Cleanup;

public sealed class CleanupSafetyClassifier
{
    private static readonly HashSet<string> ProtectedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".raw", ".cr2", ".nef",
        ".mp4", ".mov", ".avi", ".mkv", ".doc", ".docx", ".xls", ".xlsx",
        ".ppt", ".pptx", ".pdf", ".blend", ".psd", ".prproj", ".aep"
    };

    private static readonly HashSet<string> ReviewExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".rar", ".7z", ".iso"
    };

    private static readonly string[] ProtectedNameFragments =
    {
        "photo", "video", "vidéo", "souvenir", "backup", "sauvegarde", "projet",
        "work", "travail", "maison", "famille", "enfant", "bébé", "bebe", "documents",
        "images", "musique", "films", "montage", "steam", "epic", "ubisoft", "games", "jeux"
    };

    private static readonly string[] ProtectedRootFragments =
    {
        "\\program files\\", "\\program files (x86)\\", "\\onedrive\\", "\\icloud\\",
        "\\google drive\\", "\\dropbox\\"
    };

    private static readonly string[] BrowserPersonalFragments =
    {
        "login data", "password", "bookmarks", "history", "cookies", "sessions",
        "extensions", "web data", "autofill", "preferences"
    };

    private const string IconCacheProtectionReason = "Cache d'icônes Windows protégé : le supprimer modifie l'affichage du bureau et de la barre des tâches.";

    private static readonly string[] ProtectedShellRootFragments =
    {
        @"\desktop\",
        @"\microsoft\internet explorer\quick launch\",
        @"\microsoft\windows\shell\"
    };

    public CleanupClassification ClassifyPath(string path, bool isDirectory = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return CleanupClassification.Protected;
        }

        var normalized = Normalize(path);
        var extension = isDirectory ? string.Empty : Path.GetExtension(path);

        if (ProtectedExtensions.Contains(extension) ||
            ProtectedRootFragments.Any(fragment => normalized.Contains(fragment, StringComparison.OrdinalIgnoreCase)) ||
            ProtectedNameFragments.Any(fragment => ContainsPathSegment(normalized, fragment)))
        {
            return CleanupClassification.Protected;
        }

        if (ReviewExtensions.Contains(extension))
        {
            return CleanupClassification.ReviewOnly;
        }

        return CleanupClassification.ReviewOnly;
    }

    public bool CanDeleteCandidate(CleanupZoneDefinition zone, string fullPath, out string reason)
    {
        reason = string.Empty;

        if (!zone.IsExecutable || zone.Classification is not (CleanupClassification.Cleanable or CleanupClassification.AdvancedCleanable))
        {
            reason = "Zone en lecture seule ou protégée.";
            return false;
        }

        if (!CleanupPathGuard.TryValidateContainedFile(fullPath, zone.RootPath, out var normalized, out reason))
        {
            return false;
        }

        var extension = Path.GetExtension(normalized);
        var fileName = Path.GetFileName(normalized);
        var refusal = GetRemnantFileRefusal(normalized, zone.RootPath);
        reason = refusal switch
        {
            RemnantFileRefusal.IconCache => IconCacheProtectionReason,
            RemnantFileRefusal.ShellData => "Bureau, raccourcis épinglés et données du shell Windows protégés.",
            RemnantFileRefusal.ProtectedExtension => "Fichier personnel protégé.",
            RemnantFileRefusal.ReviewExtension => "Archive ou image disque à revoir manuellement.",
            _ => string.Empty
        };
        if (reason.Length > 0) return false;

        var relative = Normalize(Path.GetRelativePath(zone.RootPath, normalized));
        if (zone.Id == CleanupZoneId.WindowsThumbnailCache &&
            (relative.Contains('\\') || !fileName.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase) ||
             !extension.Equals(".db", StringComparison.OrdinalIgnoreCase)))
        {
            reason = !relative.Contains('\\') && extension.Equals(".db", StringComparison.OrdinalIgnoreCase)
                ? IconCacheProtectionReason
                : "Seules les bases de miniatures thumbcache_*.db directement à la racine sont autorisées.";
            return false;
        }

        if (refusal == RemnantFileRefusal.ProtectedName)
        {
            reason = "Nom personnel ou sensible détecté.";
            return false;
        }

        if (zone.Id is CleanupZoneId.BrowserEdgeCache or CleanupZoneId.BrowserChromeCache or
            CleanupZoneId.BrowserFirefoxCache or CleanupZoneId.BrowserBraveCache or CleanupZoneId.BrowserOperaCache)
        {
            if (BrowserPersonalFragments.Any(fragment => relative.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            {
                reason = "Donnée de profil navigateur protégée.";
                return false;
            }
        }

        if (zone.AllowedExtensions.Count > 0 && !zone.AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            reason = "Type de fichier non autorisé pour cette zone.";
            return false;
        }

        if (zone.RequiredPathFragments.Count > 0 &&
            !zone.RequiredPathFragments.Any(fragment => relative.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
        {
            reason = "Chemin non reconnu dans cette zone.";
            return false;
        }

        if (zone.ExcludedPathFragments.Any(fragment => relative.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
        {
            reason = "Chemin explicitement exclu.";
            return false;
        }

        return true;
    }

    public static RemnantFileRefusal GetRemnantFileRefusal(string fullPath, string rootPath)
    {
        var extension = Path.GetExtension(fullPath);
        if (Path.GetFileName(fullPath).StartsWith("iconcache", StringComparison.OrdinalIgnoreCase) &&
            extension.Equals(".db", StringComparison.OrdinalIgnoreCase))
            return RemnantFileRefusal.IconCache;
        var shellPath = "\\" + Normalize(fullPath).TrimStart('\\');
        if (ProtectedShellRootFragments.Any(fragment => shellPath.Contains(fragment, StringComparison.OrdinalIgnoreCase)))
            return RemnantFileRefusal.ShellData;
        if (ProtectedExtensions.Contains(extension)) return RemnantFileRefusal.ProtectedExtension;
        if (ReviewExtensions.Contains(extension)) return RemnantFileRefusal.ReviewExtension;
        return HasProtectedNameSegment(Path.GetRelativePath(rootPath, fullPath))
            ? RemnantFileRefusal.ProtectedName : RemnantFileRefusal.None;
    }

    public static bool HasProtectedNameSegment(string relativePath) =>
        ProtectedNameFragments.Any(fragment => ContainsPathSegment(Normalize(relativePath), fragment));

    public static bool IsPersonalExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return ProtectedExtensions.Contains(extension) || ReviewExtensions.Contains(extension);
    }

    public bool CanDeleteEmptyDirectory(CleanupZoneDefinition zone, string directoryPath)
    {
        if (!zone.IsExecutable || !CleanupPathGuard.IsStrictlyUnderRoot(directoryPath, zone.RootPath) ||
            CleanupPathGuard.HasReparsePointAtPath(directoryPath))
        {
            return false;
        }

        var relative = Normalize(Path.GetRelativePath(zone.RootPath, directoryPath));
        return !ProtectedNameFragments.Any(fragment => ContainsPathSegment(relative, fragment)) &&
            !zone.ExcludedPathFragments.Any(fragment => relative.Contains(fragment, StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string path) => path.Replace('/', '\\').ToLowerInvariant();

    private static bool ContainsPathSegment(string path, string fragment)
    {
        return path.Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.Contains(fragment, StringComparison.OrdinalIgnoreCase));
    }
}


public enum RemnantFileRefusal
{
    None,
    IconCache,
    ShellData,
    ProtectedExtension,
    ReviewExtension,
    ProtectedName
}
