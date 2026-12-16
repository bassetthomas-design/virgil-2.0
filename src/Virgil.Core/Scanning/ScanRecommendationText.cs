using Virgil.Contracts;

namespace Virgil.Core.Scanning;

public static class ScanRecommendationText
{
    private static readonly Dictionary<string, (string? Benefit, string Where)> Details =
        new(StringComparer.Ordinal)
        {
            [ScanAdvice.PartialError] = ("une mesure complète du PC.",
                "ACCUEIL, bouton « SCAN COMPLET », puis « SCAN RAPIDE » ou « ANALYSE APPROFONDIE »."),
            [ScanAdvice.UnknownApplications] = (null,
                "menu APPLICATIONS, bouton « ANALYSER LES APPLICATIONS »."),
            [ScanAdvice.CpuHigh] = ("le processeur est libéré pour les programmes que vous utilisez.",
                "menu RESSOURCES, bouton « ANALYSER RESSOURCES », puis « FERMER PROPREMENT » sur le programme choisi."),
            [ScanAdvice.CpuBusy] = (null,
                "menu RESSOURCES, bouton « ANALYSER RESSOURCES », si le PC rame."),
            [ScanAdvice.MemoryHigh] = ("de la mémoire libérée pour les programmes que vous utilisez.",
                "menu RESSOURCES, bouton « ANALYSER RESSOURCES », puis « FERMER PROPREMENT » sur le programme choisi."),
            [ScanAdvice.MemoryNormal] = (null,
                "menu RESSOURCES, bouton « ANALYSER RESSOURCES », pour voir quels programmes l'utilisent."),
            [ScanAdvice.HeavyProcesses] = ("moins de programmes lourds en arrière-plan.",
                "menu RESSOURCES, bouton « ANALYSER RESSOURCES », puis « PROCESSUS LOURDS »."),
            [ScanAdvice.ProcessMemory] = ("de la mémoire libérée si vous fermez ce programme.",
                "menu RESSOURCES, bouton « ANALYSER RESSOURCES », puis « FERMER PROPREMENT » sur ce programme."),
            [ScanAdvice.DiskSystem] = ("de la place libérée sur le disque de Windows, qui en a besoin pour ses mises à jour.",
                "menu NETTOYAGE, bouton « ANALYSER NETTOYAGE COMPLET », puis « NETTOYER LA SÉLECTION »."),
            [ScanAdvice.DiskOther] = ("de la place libérée sur ce disque.",
                "l'Explorateur de fichiers de Windows : Virgil ne déplace pas vos fichiers personnels."),
            [ScanAdvice.Network] = ("l'écran Réseau montre l'état de la connexion et propose une réparation si besoin.",
                "menu RÉSEAU, bouton « Actualiser », puis « Ouvrir Réparation » si besoin."),
            [ScanAdvice.Cleanup] = ("de la place libérée sur le disque, sans toucher à vos documents.",
                "menu NETTOYAGE, bouton « ANALYSER NETTOYAGE COMPLET », puis « NETTOYER LA SÉLECTION »."),
            [ScanAdvice.Updates] = ("des applications à jour, avec leurs derniers correctifs.",
                "menu MISES À JOUR, bouton « SCANNER LES MISES À JOUR », puis « TOUT METTRE À JOUR »."),
            [ScanAdvice.SensitiveUpdates] = ("vous savez ce qui sera modifié avant d'installer.",
                "menu MISES À JOUR, bouton « SCANNER LES MISES À JOUR », puis le détail de chaque mise à jour sensible."),
            [ScanAdvice.Interventions] = ("Virgil applique la réparation proposée, seulement après votre accord.",
                "menu RÉPARATION, bouton « TOUTES LES RÉPARATIONS », puis « LANCER LA SÉLECTION »."),
            [ScanAdvice.UptimeFewDays] = ("un redémarrage vide la mémoire et termine les tâches en attente.",
                "menu Démarrer de Windows, Marche/Arrêt, puis Redémarrer."),
            [ScanAdvice.UptimeWeek] = ("un redémarrage vide la mémoire et termine les tâches en attente.",
                "menu Démarrer de Windows, Marche/Arrêt, puis Redémarrer."),
            [ScanAdvice.PendingReboot] = ("la mise à jour Windows est terminée.",
                "menu Démarrer de Windows, Marche/Arrêt, puis Redémarrer. Virgil ne redémarre jamais le PC tout seul."),
            [ScanAdvice.Drivers] = (null,
                "menu MISES À JOUR, bouton « OUVRIR WINDOWS UPDATE »."),
            [ScanAdvice.GraphicsDriver] = ("les derniers correctifs du fabricant pour l'affichage et les jeux.",
                "l'application ou le site officiel du fabricant de la carte graphique."),
            [ScanAdvice.WingetMissing] = ("Virgil peut ensuite trouver et installer les mises à jour d'applications.",
                "Microsoft Store, puis menu MISES À JOUR, bouton « SCANNER LES MISES À JOUR »."),
            [ScanAdvice.ProtectedApplications] = (null,
                "menu APPLICATIONS, bouton « ANALYSER LES APPLICATIONS », si vous voulez les voir."),
            [ScanAdvice.LargeApplications] = ("de la place libérée sur le disque.",
                "menu APPLICATIONS, bouton « ANALYSER LES APPLICATIONS », puis tri par « Taille »."),
            [ScanAdvice.UninstallableApplications] = ("de la place libérée et moins de programmes installés.",
                "menu APPLICATIONS, bouton « ANALYSER LES APPLICATIONS », cochez l'application, puis « Désinstaller la sélection »."),
            [ScanAdvice.CautionApplications] = ("vous évitez de perdre des réglages ou des fichiers.",
                "menu APPLICATIONS, bouton « DÉTAILS » de l'application."),
            [ScanAdvice.WingetAvailable] = ("la liste des applications à mettre à jour, sans rien installer.",
                "ACCUEIL, bouton « SCAN COMPLET », puis « ANALYSE APPROFONDIE », ou menu MISES À JOUR, bouton « SCANNER LES MISES À JOUR »."),
            [ScanAdvice.WingetModule] = ("une liste des mises à jour qui ne dépend plus de la langue de Windows.",
                "menu MISES À JOUR, bouton « INSTALLER LE MODULE WINGET » ; Virgil vous demande confirmation avant d'installer."),
            [ScanAdvice.WindowsUpdateAvailable] = ("les derniers correctifs de sécurité de Windows.",
                "menu MISES À JOUR, bouton « TOUT METTRE À JOUR » ou « OUVRIR WINDOWS UPDATE »."),
            [ScanAdvice.WindowsUpdateUnknown] = ("vous savez si Windows est à jour.",
                "menu MISES À JOUR, bouton « OUVRIR WINDOWS UPDATE ». La raison exacte figure dans les erreurs du rapport."),
        };

    public static string Why(ScanFinding finding)
    {
        var value = finding.Value?.Trim();
        return finding.Id switch
        {
            "cpu-usage" when !string.IsNullOrEmpty(value) => $"Pourquoi : le processeur était occupé à {value} lors d'une seule mesure de 0,35 seconde pendant le scan.",
            "resources-cpu-sustained" when !string.IsNullOrEmpty(value) => $"Pourquoi : le processeur est resté occupé à {value} en moyenne pendant l'observation courte du scan (environ une seconde).",
            "memory-usage" when !string.IsNullOrEmpty(value) => $"Pourquoi : {value} de la mémoire vive est utilisée.",
            "resources-memory-high" when !string.IsNullOrEmpty(value) => $"Pourquoi : {value} de la mémoire vive est utilisée en moyenne pendant l'observation courte du scan.",
            var id when id.StartsWith("disk-", StringComparison.Ordinal) && !string.IsNullOrEmpty(value) => $"Pourquoi : le disque {finding.Id[5..]} est rempli à {value}.",
            "network-active-interface" => "Pourquoi : aucune connexion réseau active n'a été trouvée pendant le scan.",
            var id when id.StartsWith("partial-error-", StringComparison.Ordinal) => $"Pourquoi : une mesure n'a pas pu être lue pendant le scan ({finding.Description.Trim().TrimEnd('.')}).",
            "cleanup-potential-warning" or "cleanup-potential-attention" when !string.IsNullOrEmpty(value) => $"Pourquoi : l'analyse a trouvé {value} de fichiers temporaires récupérables.",
            "updates-preview" when !string.IsNullOrEmpty(value) => $"Pourquoi : mises à jour d'applications disponibles : {value}.",
            "updates-sensitive-preview" when !string.IsNullOrEmpty(value) => $"Pourquoi : mises à jour qui touchent des éléments sensibles : {value}.",
            "interventions-recommended" when !string.IsNullOrEmpty(value) => $"Pourquoi : réparations proposées après les vérifications : {value}.",
            "applications-unknown" when !string.IsNullOrEmpty(value) => $"Pourquoi : applications mal identifiées (origine ou désinstallation peu fiable) : {value}.",
            "applications-protected" when !string.IsNullOrEmpty(value) => $"Pourquoi : composants protégés (pilotes, sécurité, système) : {value}.",
            "applications-large" when !string.IsNullOrEmpty(value) => $"Pourquoi : applications de plus de 1 Go : {value}.",
            _ => FallbackWhy(finding, value)
        };
    }

    public static string Detail(string advice)
    {
        var text = advice.Trim();
        if (!Details.TryGetValue(text, out var detail))
            return text;

        var benefit = detail.Benefit is null ? "" : $" Ce que ça apporte : {detail.Benefit}";
        return $"{text}{benefit} Où : {detail.Where}";
    }

    public static IReadOnlyList<string> Detailed(SystemScanReport report)
    {
        var findings = report.Findings
            .OrderByDescending(finding => finding.Severity)
            .ToLookup(finding => finding.Recommendation?.Trim(), StringComparer.OrdinalIgnoreCase);
        return report.Recommendations.Select(advice =>
        {
            var finding = findings[advice.Trim()].FirstOrDefault();
            return finding is null ? Detail(advice) : $"{Why(finding)} {Detail(advice)}";
        }).ToArray();
    }

    private static string FallbackWhy(ScanFinding finding, string? value)
    {
        var description = finding.Description.Trim().TrimEnd('.');
        if (description.Length == 0)
            description = finding.Title.Trim();

        if (description.Length > 1 && char.IsUpper(description[0]) && char.IsLower(description[1]))
            description = char.ToLowerInvariant(description[0]) + description[1..];

        var suffix = string.IsNullOrEmpty(value) ? "" : $" ({value})";
        return $"Pourquoi : {description}{suffix}.";
    }
}
