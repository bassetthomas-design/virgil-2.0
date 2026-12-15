using System.Globalization;
using Virgil.Contracts;
using Virgil.Core.Processes;

namespace Virgil.Core.Updates;

public static class WingetFailureText
{
    public const string CatalogMessage = "Catalogue winget indisponible. Pour réparer, dans une invite de commandes administrateur : winget source reset --force, puis winget source update. Relancez ensuite l’analyse.";
    private const string PowerShellMsi = "Solution : téléchargez vous-même l’installeur MSI officiel de la dernière version PowerShell 7.6 LTS sur https://github.com/PowerShell/PowerShell/releases (fichier en .msi), installez-le, puis relancez Tout mettre à jour. Virgil ne télécharge et n’installe rien automatiquement.";

    public static string Normalize(string text) => text.ReplaceLineEndings("\n").Replace('’', '\'').Replace('‘', '\'')
        .Replace('\u00A0', ' ').Replace('\u202F', ' ');

    internal static string Output(ProcessRunResult run) => Normalize(run.StandardOutput + "\n" + run.StandardError);
    internal static bool Has(string output, params string[] markers) =>
        markers.Any(marker => output.Contains(marker, StringComparison.OrdinalIgnoreCase));

    public static bool NoInstalledPackage(string output) => output.Split('\n').Any(line =>
        string.Equals(line.Trim().TrimEnd('.'), "No installed package found matching input criteria", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(line.Trim().TrimEnd('.'), "Aucun package installé ne correspond aux critères saisis", StringComparison.OrdinalIgnoreCase));

    public static bool Catalog(string output) => Has(output, "failed in attempting to update the source", "failed to update source",
        "failed when searching source", "failed when opening source", "failed to open", "0x80070005",
        "échec de la tentative de mise à jour de la source", "échec de la mise à jour de la source",
        "échec lors de la recherche", "échec lors de l'ouverture de la ou des sources", "source indisponible");

    public static bool InstallTechnology(string output, int code) => code == unchecked((int)0x8A15008E) ||
        Has(output, "8A15008E", "install technology", "technologie d'installation", "installer type");

    public static bool InstallerFailed(string output) =>
        Has(output, "installer failed with exit code", "échec du programme d'installation avec le code de sortie");

    public static bool Msix(string output) => Has(output, ".msix");

    public static bool NoApplicableInstaller(string output, int code) => code == unchecked((int)0x8A150010) ||
        Has(output, "no applicable installer", "none of the installers are applicable",
            "aucun programme d'installation applicable", "aucun des installateurs n'est applicable");

    public static bool InProgress(string output, int code) => code is 1618 or unchecked((int)0x8A150102) ||
        Has(output, "another installation is already in progress", "une autre installation est déjà en cours");

    public static string CodeText(int code) => code is >= 0 and <= 65535
        ? code.ToString(CultureInfo.InvariantCulture) : "0x" + code.ToString("X8", CultureInfo.InvariantCulture);

    public static bool IsPowerShell(UpdateItem app) => string.Equals(app.Id, "Microsoft.PowerShell", StringComparison.OrdinalIgnoreCase);
    public static string Label(UpdateItem app) => IsPowerShell(app) ? "PowerShell 7" : string.IsNullOrWhiteSpace(app.Name) ? app.Id : app.Name;
    public static string DisplayName(UpdateItem app) => string.IsNullOrWhiteSpace(app.Name) ? Label(app) : app.Name;

    public static string Excerpt(ProcessRunResult run) => string.Join("\n", Output(run).Split('\n')
        .Select(line => line.TrimEnd())
        .Where(line => line.Length > 0 && line.Trim() is not ("-" or "\\" or "|" or "/") &&
            line.IndexOfAny(['█', '▒', '━', '■']) < 0)
        .Select(line => Clip(line.Replace('|', ' '), 200)).TakeLast(20));

    public static string Details(UpdateItem app, string command, ProcessRunResult run, string extra = "")
    {
        var decimalCode = run.ExitCode is >= 0 and <= 65535 ? $" ({CodeText(run.ExitCode)})" : "";
        var state = run.TimedOut ? " ; état=délai dépassé" : run.Cancelled ? " ; état=annulé"
            : run.LaunchError is not null ? " ; état=lancement impossible" : "";
        return AppendExcerpt($"Id={app.Id} ; source={app.SourceName} ; version demandée={app.AvailableVersion} ; commande={command} ; code=0x{run.ExitCode:X8}{decimalCode}{state}{extra}", run);
    }

    public static string AppendExcerpt(string line, ProcessRunResult run)
    {
        var header = Clip(line.ReplaceLineEndings(" ").Replace('|', ' '), 300);
        var excerpt = Excerpt(run);
        return excerpt.Length == 0 ? header : header + "\n" + excerpt;
    }

    private static string Clip(string line, int limit) => line[..Math.Min(line.Length, limit)];

    public static string TechnologyMessage(UpdateItem app) =>
        $"{Label(app)} : la nouvelle version s’installe autrement que l’actuelle (format MSI/MSIX/EXE différent). Désinstallez « {DisplayName(app)} » dans Paramètres > Applications installées, puis relancez Tout mettre à jour. Aucune désinstallation automatique.";

    public static string MissingIdentityMessage(UpdateItem app) =>
        $"{Label(app)} : WinGet ne retrouve pas l’installation actuelle par son identifiant exact ; elle a sans doute été faite dans un autre format (MSI/MSIX/EXE) que la nouvelle version. Désinstallez « {DisplayName(app)} » dans Paramètres > Applications installées, puis relancez Tout mettre à jour. Aucune désinstallation automatique.";

    public static string AccessDeniedMessage(UpdateItem app, bool msix)
    {
        if (!msix)
            return $"{Label(app)} : Windows a refusé l’installation (code 0x80070005, accès refusé). Désinstallez d’abord l’ancienne version « {DisplayName(app)} » dans Paramètres > Applications installées, puis relancez Tout mettre à jour depuis Virgil ouvert normalement, pas en tant qu’administrateur.";
        const string rejected = "Windows refuse l’installation des paquets MSIX sur ce PC (code 0x80070005, accès refusé)";
        return IsPowerShell(app) ? $"PowerShell 7 : {rejected}, et WinGet ne propose plus que ce format. {PowerShellMsi}"
            : $"{Label(app)} : {rejected}. Mettez à jour « {DisplayName(app)} » depuis le site de l’éditeur avec un installeur classique (.msi ou .exe), puis relancez Tout mettre à jour. Virgil ne télécharge et n’installe rien automatiquement.";
    }

    public static string NoInstallerMessage(UpdateItem app, int code) =>
        $"{Label(app)} : WinGet ne trouve aucun installeur compatible avec ce PC (code {CodeText(code)}). " +
        (IsPowerShell(app) ? PowerShellMsi : $"Mettez à jour « {DisplayName(app)} » depuis le site de l’éditeur, puis relancez Tout mettre à jour.");

    public static string FinishRebootMessage(int code) =>
        $"Redémarrage nécessaire pour terminer l’installation (code {CodeText(code)}). Redémarrez le PC, puis relancez Tout mettre à jour pour vérifier.";

    public const string BeforeRebootMessage = "Installation impossible avant un redémarrage (code 0x8A15010A). Redémarrez le PC, puis relancez Tout mettre à jour.";

    public static string InProgressMessage(int code) =>
        $"Une autre installation est en cours (code {CodeText(code)}). Attendez qu’elle se termine, puis relancez Tout mettre à jour.";

    internal static string VersionProblem(string key, UpdateItem app, WingetInstalledVersionResult before) => before switch
    {
        { CatalogUnavailable: true } => $"{key} : {CatalogMessage}",
        { Problem: { } problem } => $"{key} : contrôle de la version installée impossible : {problem} Relancez l’analyse.",
        { Matches: 0 } => $"{key} : installation introuvable par WinGet (identifiant exact, puis recherche par identifiant et par nom). Relancez l’analyse ; si l’application reste proposée, mettez-la à jour depuis le site de l’éditeur.",
        { Matches: > 1 } => $"{key} : {before.Matches} installations trouvées pour cet identifiant ; Virgil ne choisit pas à votre place. Désinstallez l’entrée en trop dans Paramètres > Applications installées, puis relancez Tout mettre à jour.",
        { InstalledVersion: null } => $"{key} : version installée illisible ({before.RawVersion}). Relancez l’analyse.",
        _ => $"{key} : version installée ({before.InstalledVersion}) différente de l’aperçu ({app.InstalledVersion}). Relancez l’analyse."
    };
}
