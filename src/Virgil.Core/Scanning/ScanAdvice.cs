namespace Virgil.Core.Scanning;

public static class ScanAdvice
{
    public const string PartialError = "Relancez le scan. Si le message revient, les résultats affichés restent valables.";
    public const string UnknownApplications = "Rien à faire pour l'instant : ne désinstallez pas ces applications si vous ne savez pas à quoi elles servent. Vous pouvez les voir dans Applications.";
    public const string CpuHigh = "Dans Ressources, fermez les programmes qui utilisent le plus le processeur si vous ne vous en servez pas. Si cela se répète, redémarrez le PC.";
    public const string CpuBusy = "Rien à faire pour l'instant : le processeur était chargé pendant une mesure courte, ce qui arrive souvent quand un programme travaille. Si le PC rame, regardez dans Ressources quel programme l'occupe.";
    public const string MemoryHigh = "Dans Ressources, fermez les programmes qui utilisent beaucoup de mémoire si vous ne vous en servez pas. Si cela se répète, redémarrez le PC.";
    public const string MemoryNormal = "Rien à faire pour l'instant : la mémoire est bien utilisée, c'est normal.";
    public const string HeavyProcesses = "Dans Ressources, regardez les programmes signalés : si ce sont des jeux ou des logiciels que vous utilisez, c'est normal ; sinon, fermez-les. Virgil ne ferme rien tout seul.";
    public const string ProcessMemory = "Un programme utilise beaucoup de mémoire. Dans Ressources, regardez lequel : si c'est un jeu ou un logiciel que vous utilisez, c'est normal ; sinon, fermez-le.";
    public const string DiskSystem = "Ouvrez Nettoyage et lancez le nettoyage sans risque. Si cela ne suffit pas, désinstallez les applications que vous n'utilisez plus (écran Applications).";
    public const string DiskOther = "Ce disque est presque plein : déplacez vos gros fichiers (vidéos, jeux) sur un autre disque ou un disque externe, ou supprimez ceux dont vous n'avez plus besoin.";
    public const string Network = "Si Internet ne marche pas, vérifiez le Wi-Fi ou le câble, puis ouvrez Réseau. Si tout marche, rien à faire.";
    public const string Cleanup = "Ouvrez Nettoyage, vérifiez les zones proposées et lancez le nettoyage sans risque.";
    public const string Updates = "Dans Mises à jour, cochez les applications voulues puis lancez la mise à jour.";
    public const string SensitiveUpdates = "Dans Mises à jour, lisez le détail des mises à jour sensibles avant de les installer.";
    public const string Interventions = "Ouvrez Réparation pour voir les réparations proposées ; rien ne se lance sans votre confirmation.";
    public const string UptimeFewDays = "Si le PC rame ou plante, redémarrez-le. Sinon, rien à faire.";
    public const string UptimeWeek = "Redémarrez votre PC : il est allumé depuis plus d'une semaine.";
    public const string PendingReboot = "Redémarrez votre PC pour terminer une mise à jour Windows.";
    public const string Drivers = "Rien à faire pour l'instant, sauf si un périphérique ne marche pas : ouvrez alors Windows Update (Paramètres > Windows Update > Options avancées > Mises à jour facultatives).";
    public const string GraphicsDriver = "Pour la carte graphique, si vous voulez la toute dernière version, utilisez l'outil officiel du fabricant (NVIDIA, AMD ou Intel).";
    public const string WingetMissing = "WinGet absent ou inaccessible : installez ou mettez à jour App Installer (Programme d'installation d'application) depuis le Microsoft Store.";
    public const string ProtectedApplications = "Rien à faire pour l'instant : ces composants (pilotes, sécurité, système) sont protégés et Virgil bloque leur désinstallation.";
    public const string LargeApplications = "Si vous manquez de place, regardez ces grosses applications et désinstallez celles que vous n'utilisez plus.";
    public const string UninstallableApplications = "Si vous voulez faire de la place, désinstallez les applications que vous n'utilisez plus, une par une.";
    public const string CautionApplications = "Avant de désinstaller une application classée ATTENTION, lisez son détail : elle peut garder des profils, des projets ou des sauvegardes.";
    public const string WingetAvailable = "Pour voir les mises à jour d'applications disponibles, lancez une analyse approfondie.";
    public const string WingetModule = "Pour une détection des mises à jour plus fiable, installez le module WinGet proposé par Virgil.";
    public const string WindowsUpdateAvailable = "Windows Update propose des mises à jour : installez-les.";
    public const string WindowsUpdateUnknown = "Virgil n'a pas pu lire l'état de Windows Update : ouvrez Windows Update pour voir s'il reste des mises à jour.";
}
