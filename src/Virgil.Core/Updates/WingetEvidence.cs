using Virgil.Contracts;
using Virgil.Core.Processes;

namespace Virgil.Core.Updates;

public sealed record WingetEvidence(bool Success, string Message, string? Status = null, bool Reboot = false)
{
    public string? TechnicalDetails { get; init; }
    public bool Unavailable { get; init; }

    private static async Task<string> ReadWingetNotFoundDetailsAsync(IProcessRunner runner, string executable, UpdateItem app,
        WingetCapabilities capabilities, CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "show", "--id", app.Id, "--exact", "--source", app.SourceName, "--versions" };
        if (capabilities.SupportsDisableInteractivity) arguments.Add("--disable-interactivity");
        if (capabilities.SupportsAcceptSourceAgreements) arguments.Add("--accept-source-agreements");

        cancellationToken.ThrowIfCancellationRequested();
        var versions = "non lues";
        try
        {
            var lookup = await runner.RunAsync(new(executable, arguments, TimeSpan.FromSeconds(60)), cancellationToken).ConfigureAwait(false);
            if (Problem(lookup) is null) versions = ReadKnownWingetVersions(lookup.StandardOutput);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Le diagnostic facultatif ne doit pas remplacer l'erreur de la mise à jour.
        }
        cancellationToken.ThrowIfCancellationRequested();
        var details = $"Id={app.Id} ; source={app.SourceName} ; version demandée={app.AvailableVersion} ; code=0x8A150014 ; versions connues={versions}"
            .ReplaceLineEndings(" ").Replace('|', ' ');
        return details[..Math.Min(details.Length, 300)];
    }

    private static string ReadKnownWingetVersions(string output)
    {
        var lines = output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries);
        var separator = Array.FindIndex(lines, line => line.Length >= 3 && line.All(character => character == '-'));
        if (separator < 0) return "non lues";

        var versions = lines.Skip(separator + 1)
            .Where(line => line.Length > 0 && !line.Any(char.IsWhiteSpace))
            .Take(10).ToArray();
        return versions.Length == 0 ? "non lues" : string.Join(", ", versions);
    }

    public static bool Supported(UpdateItem app) =>
        app.SourceName is "winget" or "msstore" && !app.RequiresExplicitTarget && !app.IsIdTruncated && !app.IsInstalledVersionUnknown
        && !string.IsNullOrWhiteSpace(app.InstalledVersion) && !DriverOfficialPackageCatalog.IsFirmware(app)
        && !DriverOfficialPackageCatalog.IsDriverPackage(app);

    public static string? Problem(ProcessRunResult result)
    {
        var output = result.StandardOutput + "\n" + result.StandardError;
        bool Has(params string[] markers) => markers.Any(s => output.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (result.TimedOut || result.Cancelled || result.LaunchError is not null)
            return "WinGet interrompu ou indisponible.";
        if (result.ExitCode == unchecked((int)0x8A15008E) || Has("8A15008E", "install technology", "technologie d’installation", "technologie d'installation", "installer type"))
            return "Technologies incompatibles (MSI/MSIX/EXE) : suivre la migration officielle de l’éditeur. Aucune désinstallation automatique.";
        if (Has("Failed to update source", "failed when searching source", "failed to open", "0x80070005", "échec de la mise à jour de la source", "échec lors de la recherche", "source indisponible"))
            return "Source WinGet inaccessible : contrôle incomplet. Vérifiez les sources et les droits.";
        if (Has("Skipping ", "skipped", "ignoré", "épinglé", "pinned", "not applicable", "failed", "échec", "0x8A15") || !string.IsNullOrWhiteSpace(result.StandardError))
            return "WinGet : élément ignoré, épinglé ou échec partiel. Vérifiez la source et le canal officiel de l’éditeur.";
        return result.ExitCode == 0 ? null : $"WinGet : erreur 0x{result.ExitCode:X8}.";
    }

    public static bool ExplicitEmpty(string output) => output.Split('\n').Any(line =>
        line.Trim().TrimEnd('.') is "No installed package found matching input criteria" or "No applicable upgrade found"
            or "Aucun package installé ne correspond aux critères saisis" or "Aucune mise à niveau applicable trouvée");

    public static async Task<WingetEvidence> RunAsync(IProcessRunner runner, WingetInstalledVersionCheck check,
        string executable, UpdateItem app, WingetCapabilities capabilities, CancellationToken token)
    {
        var scope = app.Scope is "user" or "machine" ? app.Scope : null;
        var key = $"{app.SourceName}/{app.Id} ({scope ?? "portée inconnue"})";
        if (!Supported(app)) return new(false, $"{key} : cible non vérifiable, voir l’éditeur.", "bloquée");
        var before = await check.CheckAsync(executable, app, capabilities, token).ConfigureAwait(false);
        if (before.Confirmed) return new(true, $"{key} : déjà à jour (vérifié : {before.InstalledVersion}).", "à jour");
        if (before.InstalledVersion is not { } initial || !WingetInstalledVersionCheck.VersionsMatch(initial, app.InstalledVersion))
            return new(false, $"{key} : version absente, ambiguë ou différente de l’aperçu ({before.InstalledVersion ?? "?"}). Relancez l’analyse.", "à vérifier");

        var args = WingetUpdateExecutionService.BuildUpgradeArguments(app.Id, capabilities, app.SourceName).ToList();
        args.AddRange(["--version", app.AvailableVersion]);
        if (scope != null) args.AddRange(["--scope", scope]);
        token.ThrowIfCancellationRequested();
        var run = await runner.RunAsync(new(executable, args, TimeSpan.FromMinutes(20)), CancellationToken.None).ConfigureAwait(false);
        var after = await check.CheckAsync(executable, app, capabilities, token).ConfigureAwait(false);
        var proof = $"{key} : {initial} → {after.InstalledVersion ?? "?"} (cible {app.AvailableVersion})";
        if (Problem(run) is { } problem)
        {
            string? details = null;
            if (run.ExitCode == unchecked((int)0x8A150014))
            {
                problem = WingetExitCodeMessages.Describe(run, app.Id, app.Name).Message
                    + " Vérifiez la source et le format MSI/MSIX/EXE chez l’éditeur.";
                details = await ReadWingetNotFoundDetailsAsync(runner, executable, app, capabilities, token).ConfigureAwait(false);
            }
            else if (run.ExitCode is unchecked((int)0x8A150101) or unchecked((int)0x8A150103) or unchecked((int)0x8A150111) or 3010)
                problem = WingetExitCodeMessages.Describe(run, app.Id, app.Name).Message;
            if (string.Equals(app.Id, "Microsoft.PowerShell", StringComparison.OrdinalIgnoreCase))
                problem += " Pour changer de format, suivez la migration officielle de PowerShell : https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows";
            return new(false, $"{proof}. {problem}", "en erreur", run.ExitCode == 3010) { TechnicalDetails = details };
        }
        return after.Confirmed ? new(true, $"{proof}. Application mise à jour : {app.Name}.", "mis à jour")
            : new(false, $"{proof}. {after.FailureMessage(app.AvailableVersion)}", "à vérifier");
    }
}
