using Virgil.Contracts;
using Virgil.Core.Interventions;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using System.Text.Json;

namespace Virgil.Infrastructure.Windows;

public sealed class WindowsUpdateSequenceBackend(
    IProcessRunner runner,
    ElevatedHelperRequestStore store,
    IElevatedProcessLauncher launcher,
    Func<string> helperPath,
    WingetAvailabilityService? wingetAvailability = null,
    IStoreUpdateClient? storeClient = null,
    IDriverFinalPassBackend? finalInventory = null,
    WingetInstalledVersionCheck? versionCheck = null) : IUpdateSequenceBackend, IStoreUpdateBackend, IOutsideWingetBackend, ISteamUpdateBackend, IDriverSequenceBackend, IDriverFinalPassBackend
{
    private IReadOnlyList<DriverUpdateOutcome> _knownDriverUpdates = [];
    public IReadOnlyList<DriverUpdateOutcome> KnownDriverUpdates => _knownDriverUpdates;
    private IDriverPackageSource? _driverPackages;
    public IDriverInventoryReader DriverInventory => new DriverWindowsInventory(runner);
    public IBiosInformationReader Bios => new BiosWindowsReader(runner);
    public IDriverPackageSource DriverPackages => _driverPackages ??= new DriverPackageWindowsSource(runner, wingetAvailability ?? new WingetAvailabilityService(runner));
    public Task<DriverFinalPassInventory> ReadFinalApplicationsAsync(CancellationToken token) =>
        finalInventory?.ReadFinalApplicationsAsync(token)
        ?? new DriverFinalPassWindowsReader(runner, wingetAvailability ?? new WingetAvailabilityService(runner)).ReadAsync(token);
    private ISteamClient? _steamClient;
    public ISteamClient SteamClient => _steamClient ??= new SteamWindowsClient(runner);
    private StoreUpdateService? _storeUpdates;
    private OutsideWingetInventory? _outsideWinget;
    public StoreUpdateService StoreUpdates => _storeUpdates ??= new(storeClient ?? new StoreWindowsClient(runner));
    public OutsideWingetInventory OutsideWinget => _outsideWinget ??= new(new OutsideWingetWindowsReader(runner));
    private int? _restorePointSequenceNumber;
    private bool _prepared;
    private bool _sourceUpdated;
    private string _restoreSessionId = string.Empty;
    public async Task<UpdateSourceVerification> VerifyAsync(UpdateComponent component, CancellationToken token)
    {
        if (component == UpdateComponent.Store)
            return new(component, "à vérifier", "à terminer dans le Microsoft Store");
        // Scripts fermés, en lecture seule, sans élévation ni commande d'installation.
        var query = component switch
        {
            UpdateComponent.Defender => "$s=Get-MpComputerStatus -ErrorAction Stop; if ($null -eq $s.AntivirusSignatureLastUpdated -or $null -eq $s.AntivirusSignatureAge) { throw 'État absent' }; if ($s.AntivirusEnabled -and -not $s.DefenderSignaturesOutOfDate -and $s.AntivirusSignatureAge -eq 0) { 'VIRGIL_CURRENT' } else { 'VIRGIL_REMAINING' }",
            UpdateComponent.MicrosoftUpdate => "$m=New-Object -ComObject Microsoft.Update.ServiceManager; if (@($m.Services | Where-Object { $_.ServiceID -eq '7971f918-a847-4430-9279-4a52d1efe18d' }).Count -gt 0) { 'VIRGIL_CURRENT' } else { 'VIRGIL_REMAINING' }",
            UpdateComponent.Windows or UpdateComponent.WindowsFeatureUpgrade => "$s=New-Object -ComObject Microsoft.Update.Session; $q=$s.CreateUpdateSearcher(); $m=New-Object -ComObject Microsoft.Update.ServiceManager; if (@($m.Services | Where-Object { $_.ServiceID -eq '7971f918-a847-4430-9279-4a52d1efe18d' }).Count -gt 0) { $q.ServerSelection=3; $q.ServiceID='7971f918-a847-4430-9279-4a52d1efe18d' }; $r=$q.Search(\"IsInstalled=0 and IsHidden=0 and Type='Software'\"); if ($r.ResultCode -ne 2) { throw 'VIRGIL_WUA_001' }; if ($r.Updates.Count -eq 0) { 'VIRGIL_CURRENT' } else { 'VIRGIL_REMAINING' }",
            UpdateComponent.Driver => "$s=New-Object -ComObject Microsoft.Update.Session; $q=$s.CreateUpdateSearcher(); $m=New-Object -ComObject Microsoft.Update.ServiceManager; if (@($m.Services | Where-Object { $_.ServiceID -eq '7971f918-a847-4430-9279-4a52d1efe18d' }).Count -gt 0) { $q.ServerSelection=3; $q.ServiceID='7971f918-a847-4430-9279-4a52d1efe18d' }; $r=$q.Search(\"IsInstalled=0 and IsHidden=0 and Type='Driver'\"); if ($r.ResultCode -ne 2) { throw 'VIRGIL_WUA_001' }; if ($r.Updates.Count -eq 0) { 'VIRGIL_CURRENT' } else { 'VIRGIL_REMAINING' }",
            _ => null
        };
        if (query is null) return new(component, "indisponible", "Contrôle final non disponible.");
        if (component == UpdateComponent.Driver)
            query = query.Replace("if ($r.Updates.Count -eq 0) { 'VIRGIL_CURRENT' } else { 'VIRGIL_REMAINING' }",
                "ConvertTo-Json -Compress -InputObject @($r.Updates | ForEach-Object { @{Identity=($_.Identity.UpdateID + ':' + $_.Identity.RevisionNumber);Title=$_.Title;Status='reste à installer';Message='Ce pilote reste proposé.'} })", StringComparison.Ordinal);
        var result = await runner.RunAsync(new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command",
            "$ErrorActionPreference='Stop'; " + query], TimeSpan.FromSeconds(40)), token).ConfigureAwait(false);
        if (result.StandardError.Contains("VIRGIL_WUA_001", StringComparison.Ordinal)
            || result.StandardOutput.Contains("VIRGIL_WUA_001", StringComparison.Ordinal))
            return new(component, "indisponible", "Recherche finale incomplète ; état de la source non prouvé.");
        if (result.ExitCode != 0 || result.TimedOut || result.Cancelled || result.LaunchError is not null)
            return new(component, "indisponible", "Lecture de la source impossible ou délai dépassé.");
        if (component == UpdateComponent.Driver && result.StandardOutput.TrimStart().StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                var items = JsonSerializer.Deserialize<DriverUpdateOutcome[]>(result.StandardOutput) ?? [];
                _knownDriverUpdates = items.ToArray();
                return new(component, items.Length > 0 ? "reste à installer" : "à jour", "Contrôle final des pilotes effectué.") { DriverItems = items };
            }
            catch (JsonException) { return new(component, "indisponible", "Contrôle final des pilotes illisible."); }
        }
        return result.StandardOutput.Trim() switch
        {
            "VIRGIL_CURRENT" => new(component, "à jour", "Contrôle final : aucun reste détecté pour cette source."),
            "VIRGIL_REMAINING" => new(component, "reste à installer", "Contrôle final : reste détecté pour cette source."),
            _ => new(component, "indisponible", "Contrôle final sans résultat exploitable.")
        };
    }
    public void BeginExecution(string restoreSessionId)
    {
        _restoreSessionId = restoreSessionId;
        _restorePointSequenceNumber = null;
        _prepared = false;
        _sourceUpdated = false;
    }

    public Task<IReadOnlyList<string>> DetectLaunchersAsync(CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var inventory = await new Virgil.Core.Applications.ApplicationRegistryReader().ReadAsync(cancellationToken).ConfigureAwait(false);
        return LauncherCatalog.Detect(inventory.Applications.Select(app => app.DisplayName));
    }, cancellationToken);

    public static bool IsSafePackageId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= 256 &&
        char.IsAsciiLetterOrDigit(id[0]) && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+' or '\\' or '{' or '}');
    public static bool IsSafeVersion(string version) => !string.IsNullOrWhiteSpace(version) && version.Length <= 128 &&
        char.IsAsciiLetterOrDigit(version[0]) && version.Any(char.IsAsciiDigit) &&
        version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '+' or '~');

    public async Task<UpdateSequenceStepResult> ExecuteAsync(UpdateSequenceStep step, CancellationToken cancellationToken)
    {
        if (step.Component == UpdateComponent.Launcher)
            return new(step, false, false, "À faire dans le lanceur");
        if (step.Component is UpdateComponent.Winget or UpdateComponent.WingetFinal)
        {
            var app = step.Application;
            if (step.Component == UpdateComponent.Winget && (app is null || string.IsNullOrWhiteSpace(app.Id) || app.IsIdTruncated || !IsSafePackageId(app.Id) || !IsSafeVersion(app.AvailableVersion)))
                return new(step, false, false, "Identité ou version de l’application incomplète. Relancez l’analyse.");
            var detection = await (wingetAvailability ?? new WingetAvailabilityService(runner)).DetectAsync(cancellationToken).ConfigureAwait(false);
            if (!detection.IsAvailable || string.IsNullOrWhiteSpace(detection.ExecutablePath)) return new(step, false, false, "Source des applications indisponible.");
            cancellationToken.ThrowIfCancellationRequested();
            var capabilities = WingetAvailabilityService.GetCapabilities(detection.Version);
            var notes = new List<string>();
            if (!_sourceUpdated || step.Component == UpdateComponent.WingetFinal && step.Id != UpdateSequenceService.WingetBulkId)
            {
                var source = await runner.RunAsync(new(detection.ExecutablePath, ["source", "update"], TimeSpan.FromMinutes(2)), cancellationToken).ConfigureAwait(false);
                notes.Add(source.ExitCode == 0 ? "Sources des applications actualisées." : "Actualisation des sources des applications impossible ; poursuite de la passe.");
                _sourceUpdated = true;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var args = step.Component == UpdateComponent.WingetFinal ? BuildFinalArguments(capabilities).ToList() : WingetUpdateExecutionService.BuildUpgradeArguments(app!.Id, capabilities, app.SourceName).ToList();
            if (step.Component == UpdateComponent.Winget) args.AddRange(["--version", app!.AvailableVersion]);
            if (step.Component == UpdateComponent.WingetFinal && !capabilities.SupportsIncludePinned) notes.Add("Version ancienne du gestionnaire d’applications : option --include-pinned retirée.");
            var result = await runner.RunAsync(new(detection.ExecutablePath, args, TimeSpan.FromMinutes(20)), CancellationToken.None).ConfigureAwait(false);
            var (message, alreadyCurrent) = WingetExitCodeMessages.Describe(result, app?.Id, app?.Name);
            var completed = !result.TimedOut && !result.Cancelled && result.LaunchError is null;
            var current = completed && step.Component == UpdateComponent.Winget && alreadyCurrent;
            var success = completed && (result.ExitCode == 0 || current);
            if (success && !current)
            {
                // La passe globale n’est associée à aucune application.
                message = $"Application mise à jour{(app is null ? "" : $" : {app.Name}")}.";
                if (step.Component == UpdateComponent.Winget && versionCheck is not null)
                {
                    var verification = await versionCheck.CheckAsync(detection.ExecutablePath, app!, capabilities, cancellationToken).ConfigureAwait(false);
                    success = verification.Confirmed;
                    if (!success) message = verification.FailureMessage(app!.AvailableVersion);
                }
            }
            else if (!completed) message = "Exécution WinGet interrompue ou impossible.";
            else if (alreadyCurrent && !current) message = $"Mise à jour non terminée (code WinGet {result.ExitCode}).";
            var technicalDetails = result.ExitCode == unchecked((int)0x8A150014) && step.Component == UpdateComponent.Winget
                ? await ReadWingetNotFoundDetailsAsync(detection.ExecutablePath, app!, capabilities, cancellationToken).ConfigureAwait(false)
                : null;
            return new(step, success, result.ExitCode == 3010, string.Join("\n", notes.Append(message)))
            {
                VerifiedStatus = current ? "à jour" : null,
                TechnicalDetails = technicalDetails
            };
        }
        var grouped = await ExecuteGroupAsync([step], cancellationToken).ConfigureAwait(false);
        return grouped.First(result => result.Step == step);
    }

    private async Task<string> ReadWingetNotFoundDetailsAsync(string executable, UpdateItem app,
        WingetCapabilities capabilities, CancellationToken cancellationToken)
    {
        var arguments = new List<string> { "show", "--id", app.Id, "--exact" };
        var source = "non précisée";
        if (WingetInstalledVersionCheck.IsValidSource(app.SourceName))
        {
            source = app.SourceName;
            arguments.AddRange(["--source", source]);
        }
        arguments.Add("--versions");
        if (capabilities.SupportsDisableInteractivity) arguments.Add("--disable-interactivity");
        if (capabilities.SupportsAcceptSourceAgreements) arguments.Add("--accept-source-agreements");

        var lookup = await runner.RunAsync(new(executable, arguments, TimeSpan.FromSeconds(60)), cancellationToken).ConfigureAwait(false);
        var versions = lookup is { ExitCode: 0, TimedOut: false, Cancelled: false, LaunchError: null }
            ? ReadKnownWingetVersions(lookup.StandardOutput)
            : "non lues";
        var details = $"Id={app.Id} ; source={source} ; version demandée={app.AvailableVersion} ; code=0x8A150014 ; versions connues={versions}"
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

    public static IReadOnlyList<string> BuildFinalArguments(WingetCapabilities capabilities)
    {
        var args = new List<string> { "upgrade", "--all" };
        if (capabilities.SupportsIncludeUnknown) args.Add("--include-unknown");
        if (capabilities.SupportsIncludePinned) args.Add("--include-pinned");
        args.AddRange(["--force", "--accept-source-agreements", "--accept-package-agreements", "--silent", "--disable-interactivity"]);
        return args;
    }

    public Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(IReadOnlyList<UpdateSequenceStep> steps, CancellationToken token) =>
        ExecuteGroupAsync(steps, null, token);

    public async Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(
        IReadOnlyList<UpdateSequenceStep> steps, IProgress<string>? detail, CancellationToken token)
    {
        var prepare = steps.All(s => s.Component is UpdateComponent.Defender or UpdateComponent.MicrosoftUpdate);
        if (!_prepared && !prepare)
        {
            var protection = await RunHelperAsync(InterventionId.PrepareMicrosoftUpdates, "", detail, token).ConfigureAwait(false);
            if (!_prepared || token.IsCancellationRequested) return steps.Select(s => new UpdateSequenceStepResult(s, false, protection.Reboot, ReadableOutput(protection.Message)) { SafetyBlocked = !_prepared }).ToArray();
        }
        if (!prepare && _restorePointSequenceNumber is null) return steps.Select(s => new UpdateSequenceStepResult(s, false, false, "Point de restauration non vérifié. Installation bloquée.") { SafetyBlocked = true }).ToArray();
        var identity = string.Join(",", steps.Select(s => s.Component switch
        {
            UpdateComponent.Defender => "defender",
            UpdateComponent.MicrosoftUpdate => "microsoft-update",
            UpdateComponent.Windows => "software",
            UpdateComponent.Driver => s.IsSingleItem && s.Id.StartsWith("WU:", StringComparison.Ordinal) ? "driver:" + s.Id[3..] : "drivers",
            UpdateComponent.Store => "store",
            UpdateComponent.WindowsFeatureUpgrade => "windows-feature-upgrade",
            _ => throw new InvalidOperationException("Composant inconnu.")
        }));
        var result = await RunHelperAsync(prepare ? InterventionId.PrepareMicrosoftUpdates : InterventionId.InstallMicrosoftUpdates, identity, detail, token).ConfigureAwait(false);
        var output = ParseOutput(result.Message);
        var results = new List<UpdateSequenceStepResult>();
        if (prepare)
        {
            var restoreNotes = output.Where(line => line.Step == "restore-point" && line.Status is not ("OK" or nameof(RestoreProtocolStatus.DETAIL))).Select(line => line.Message);
            var restoreOpening = output.Any(line => line is { Step: "restore-point", Status: "INFO" })
                ? $"Point de restauration retenu (numéro {_restorePointSequenceNumber})."
                : $"Point de restauration vérifié (numéro {_restorePointSequenceNumber}).";
            var restoreMessage = _prepared
                ? WithoutProgressMessages(string.Join("\n", restoreNotes.Prepend(restoreOpening)))
                : ReadableOutput(result.Message);
            results.Add(new(new("restore", "Point de restauration", UpdateComponent.Restore), _prepared, false, restoreMessage) { RestorePointVerified = result.HasResponse ? _prepared : null, SafetyBlocked = !_prepared,
                TechnicalDetails = output.FirstOrDefault(line => line.Step == "restore-point" && line.Status == nameof(RestoreProtocolStatus.DETAIL))?.Message });
        }
        foreach (var step in steps)
        {
            if (step.Component == UpdateComponent.Driver)
            {
                var items = output.Where(line => line.Step == "driver-item" && line.Status == "RESULT")
                    .Select(line => JsonSerializer.Deserialize<DriverUpdateOutcome>(line.Message)!)
                    .Where(item => !string.IsNullOrWhiteSpace(item.Identity)).GroupBy(item => item.Identity).Select(group => group.Last()).ToArray();
                if (items.Length > 0)
                {
                    results.AddRange(items.Select(item => new UpdateSequenceStepResult(new("WU:" + item.Identity, item.Title, UpdateComponent.Driver),
                        item.Status is "mis à jour" or "à jour", item.RebootRequired, WithoutProgressMessages(item.Message))
                        { VerifiedStatus = item.Status, WasSkipped = item.Status is "non lancée" or "non pris en charge automatiquement" }));
                    continue;
                }
            }
            var lines = output.Where(line => line.Step == Token(step.Component)).ToArray();
            var wasUnavailable = step.Component == UpdateComponent.Store && lines.Any(line => line.Status == "UNAVAILABLE") &&
                !lines.Any(line => line.Status is "FAILED" or "CANCELLED");
            var succeeded = lines.Length == 0 ? !prepare && result.Success : !lines.Any(line => line.Status is "FAILED" or "CANCELLED" or "UNAVAILABLE") && lines.Any(line => line.Status == "OK");
            var message = lines.Length == 0
                ? (output.Count == 0 ? ReadableOutput(result.Message) : string.Join("\n", output.Where(line => line.Step == "maintenance").Select(line => line.Message)))
                : string.Join("\n", lines.Select(line => line.Message).Distinct(StringComparer.Ordinal));
            message = WithoutProgressMessages(message);
            if (wasUnavailable) message = "Scan Store non disponible sur ce PC (information, best effort).";
            if (string.IsNullOrWhiteSpace(message)) message = succeeded ? "Étape terminée." : "Étape non terminée.";
            results.Add(new(step, succeeded, result.Reboot, message) { WasUnavailable = wasUnavailable,
                VerifiedStatus = step.Component == UpdateComponent.Driver ? token.IsCancellationRequested ? "non lancée" : succeeded ? "à jour" : "en erreur" : null });
        }
        return results;
    }

    private enum RestoreProtocolStatus { DETAIL }

    private sealed record OutputLine(string Step, string Status, string Message);
    private static IReadOnlyList<OutputLine> ParseOutput(string message) => message.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Where(line => line.StartsWith("VIRGIL|", StringComparison.Ordinal))
        .Select(line => line.Split('|', 4)).Where(parts => parts.Length == 4)
        .Select(parts => new OutputLine(parts[1], parts[2], parts[3].TrimEnd('\r'))).ToArray();
    private static string ReadableOutput(string message)
    {
        var lines = ParseOutput(message);
        if (lines.Count == 0) return WithoutProgressMessages(message.Replace("VIRGIL|", "", StringComparison.Ordinal));
        return WithoutProgressMessages(string.Join("\n", lines.Where(line => line.Step != "restore-point" || line.Status is not ("OK" or nameof(RestoreProtocolStatus.DETAIL))).Select(line => line.Message)));
    }
    private static string WithoutProgressMessages(string message) =>
        string.Join("\n", message.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !line.Contains("ne peut pas être interrompu", StringComparison.OrdinalIgnoreCase)));

    private static string Token(UpdateComponent component) => component switch
    {
        UpdateComponent.Defender => "defender", UpdateComponent.MicrosoftUpdate => "microsoft-update",
        UpdateComponent.Windows => "software", UpdateComponent.Driver => "drivers", UpdateComponent.Store => "store",
        UpdateComponent.WindowsFeatureUpgrade => "windows-feature-upgrade", _ => ""
    };

    private async Task<(bool Success, bool Reboot, string Message, bool HasResponse)> RunHelperAsync(InterventionId action, string identity,
        IProgress<string>? detail, CancellationToken cancellationToken)
    {
        var file = await store.CreateAsync(action, cancellationToken, identity, _restoreSessionId, _restorePointSequenceNumber).ConfigureAwait(false);
        var helperFinished = false;
        try
        {
            var cancellationRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => cancellationRequested.TrySetResult());
            var launch = launcher.RunElevatedAsync(helperPath(), file.RequestPath, CancellationToken.None);
            string? lastStep = null;
            while (!launch.IsCompleted)
            {
                if (cancellationToken.IsCancellationRequested) store.RequestCancel(file);
                if (detail is not null)
                {
                    try
                    {
                        var update = await store.ReadProgressAsync(file, CancellationToken.None).ConfigureAwait(false);
                        if (!launch.IsCompleted && update is { Step.Length: > 0 } && update.Step != lastStep)
                        {
                            lastStep = update.Step;
                            detail.Report(lastStep);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        // La progression est facultative. Le résultat du helper reste la source du verdict.
                    }
                }
                using var wait = new CancellationTokenSource();
                var tick = Task.Delay(500, wait.Token);
                await Task.WhenAny(launch, tick, cancellationToken.IsCancellationRequested ? tick : cancellationRequested.Task)
                    .ConfigureAwait(false);
                wait.Cancel();
            }
            await launch.ConfigureAwait(false);
            helperFinished = true;
            if (cancellationToken.IsCancellationRequested) store.RequestCancel(file);
            var result = await store.ReadResultAsync(file, CancellationToken.None).ConfigureAwait(false);
            var message = result?.ReadableError ?? result?.SummaryOutput ?? "Assistant élevé sans résultat.";
            var success = result?.Status is InterventionStatus.Completed or InterventionStatus.RebootRequired;
            if (action == InterventionId.PrepareMicrosoftUpdates)
            {
                var number = message.Split('\n').FirstOrDefault(line => line.StartsWith("VIRGIL|restore-point|OK|", StringComparison.Ordinal))?.Split('|').Last();
                _restorePointSequenceNumber = int.TryParse(number, out var parsed) && parsed > 0 ? parsed : null;
                _prepared = _restorePointSequenceNumber is not null;
            }
            return (success, result?.RebootRequired == true, message, result is not null);
        }
        finally { if (helperFinished) store.Cleanup(file); }
    }
}
