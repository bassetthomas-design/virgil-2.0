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
    private readonly UpdateProbes _probes = new(runner);
    public Task<string?> BlockReasonAsync(CancellationToken token) => _probes.BlockReasonAsync(token);

    public async Task<IReadOnlyList<UpdateSequenceStep>?> WindowsPlanAsync(CancellationToken token)
    {
        var catalog = await _probes.CatalogAsync(token).ConfigureAwait(false);
        var steps = new List<UpdateSequenceStep>();
        void Info(string id, string title) => steps.Add(new(id, title, UpdateComponent.Windows) { InformationOnly = true });
        if (catalog is null) Info("wu-unavailable", "Windows Update : vérification indisponible. Aucune installation Windows.");
        else
        {
            if (catalog.Reboot) Info("wu-reboot", "Windows Update : redémarrage requis.");
            if (!catalog.Microsoft) Info("mu-missing", "Microsoft Update non inscrit : nouvelle analyse après inscription.");
            if (catalog.Offers.Length == 0) Info("wu-empty", catalog.Service + " : aucune offre détectée (vérifié).");
            steps.AddRange(catalog.Offers.OrderBy(o => o.Feature).Select(o => o.Step(catalog.Service)));
        }
        var defender = await _probes.DefenderAsync(token).ConfigureAwait(false);
        Info("defender-versions", defender == null ? "Defender : versions indisponibles." :
            $"Defender : signatures {defender.Signature}, moteur {defender.Engine}, plateforme {defender.Platform} (Windows Update).");
        return steps;
    }

    public async Task<UpdateSourceVerification> VerifyAsync(UpdateComponent component, CancellationToken token)
    {
        if (component == UpdateComponent.Store)
            return new(component, "à vérifier", "à terminer dans le Microsoft Store");
        if (component == UpdateComponent.Defender)
        {
            var state = await _probes.DefenderAsync(token).ConfigureAwait(false);
            return new(component, state?.Current == true ? "à jour" : state == null ? "indisponible" : "à vérifier",
                state?.Describe() ?? "État de Defender indisponible.");
        }
        var catalog = await _probes.CatalogAsync(token).ConfigureAwait(false);
        if (catalog == null) return new(component, "indisponible", "Recherche Windows Update incomplète ou indisponible.");
        if (component == UpdateComponent.MicrosoftUpdate)
            return new(component, catalog.Microsoft ? "à jour" : "à vérifier", catalog.Microsoft
                ? "Inscription Microsoft Update vérifiée, pas la couverture de tous les produits." : "Windows Update seul.");
        var items = catalog.Offers.Where(o => o.Step(catalog.Service).Component == component)
            .Select(o => new DriverUpdateOutcome(o.Identity, o.Title, o.Firmware ? "non pris en charge automatiquement" : "reste à installer",
                o.Step(catalog.Service).Title)).ToArray();
        if (component == UpdateComponent.Driver) _knownDriverUpdates = items;
        return new(component, catalog.Reboot ? "redémarrage nécessaire" : items.Length > 0 ? "reste à installer" : "à jour",
            $"{catalog.Service} : {items.Length} offre(s) restante(s).")
            { DriverItems = items, HasRemaining = items.Length > 0 };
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
        var names = inventory.Applications.Select(app => app.DisplayName).ToList();
        if (new SteamWindowsReadAccess().ReadExecutablePath() != null) names.Add("Steam");
        return LauncherCatalog.Detect(names);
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
        if (step.Component == UpdateComponent.WingetFinal)
            return new(step, true, false, "Contrôle final en lecture seule ; aucune installation supplémentaire.");
        if (step.Component == UpdateComponent.Winget)
        {
            var app = step.Application;
            if (app == null || app.Id != step.Id || !WingetEvidence.Supported(app) || !IsSafePackageId(app.Id)
                || !IsSafeVersion(app.AvailableVersion) || app.Status != UpdateItemStatus.Available)
                return new(step, false, false, "Cible WinGet non vérifiable ou non autorisée.") { SafetyBlocked = true };
            var detection = await (wingetAvailability ?? new WingetAvailabilityService(runner)).DetectAsync(cancellationToken).ConfigureAwait(false);
            if (!detection.IsAvailable || string.IsNullOrWhiteSpace(detection.ExecutablePath))
                return new(step, false, false, "Source des applications indisponible.");
            var capabilities = WingetAvailabilityService.GetCapabilities(detection.Version);
            if (!_sourceUpdated)
            {
                var arguments = new List<string> { "source", "update" };
                if (capabilities.SupportsDisableInteractivity) arguments.Add("--disable-interactivity");
                var source = await runner.RunAsync(new(detection.ExecutablePath, arguments, TimeSpan.FromMinutes(2)), cancellationToken).ConfigureAwait(false);
                if (WingetEvidence.Problem(source) is { } problem)
                    return new(step, false, false, problem)
                    {
                        WasUnavailable = true,
                        TechnicalDetails = WingetFailureText.Details(app, "source update", source)
                    };
                _sourceUpdated = true;
            }
            var evidence = await WingetEvidence.RunAsync(runner, versionCheck ?? new(runner), detection.ExecutablePath, app,
                capabilities, cancellationToken).ConfigureAwait(false);
            return new(step, evidence.Success, evidence.Reboot, evidence.Message)
                { VerifiedStatus = evidence.Status, WasUnavailable = evidence.Unavailable, TechnicalDetails = evidence.TechnicalDetails ?? evidence.Message };
        }
        var grouped = await ExecuteGroupAsync([step], cancellationToken).ConfigureAwait(false);
        return grouped.First(result => result.Step == step);
    }

    public static IReadOnlyList<string> BuildFinalArguments(WingetCapabilities capabilities) =>
        WingetUpdateScanService.BuildScanArguments(capabilities);

    public Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(IReadOnlyList<UpdateSequenceStep> steps, CancellationToken token) =>
        ExecuteGroupAsync(steps, null, token);

    public async Task<IReadOnlyList<UpdateSequenceStepResult>> ExecuteGroupAsync(
        IReadOnlyList<UpdateSequenceStep> steps, IProgress<string>? detail, CancellationToken token)
    {
        if (steps.Any(step => step.IsInformational || step.Component is UpdateComponent.Driver or UpdateComponent.Windows
            or UpdateComponent.WindowsFeatureUpgrade && (!step.Id.StartsWith("WU:", StringComparison.Ordinal)
                || !WindowsUpdateTarget.Valid("software:" + step.Id[3..]))))
            return steps.Select(step => new UpdateSequenceStepResult(step, false, false, "Identité Windows non confirmée.")
                { SafetyBlocked = true }).ToArray();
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
            UpdateComponent.Windows or UpdateComponent.Driver or UpdateComponent.WindowsFeatureUpgrade
                when s.Id.StartsWith("WU:", StringComparison.Ordinal) =>
                    WindowsUpdateTarget.Kind(s.Component == UpdateComponent.Driver, s.Component == UpdateComponent.WindowsFeatureUpgrade,
                        s.RequiresOptIn) + ":" + s.Id[3..],
            _ => throw new InvalidOperationException("Composant inconnu.")
        }));
        var before = steps.Any(s => s.Component == UpdateComponent.Defender)
            ? await _probes.DefenderAsync(token).ConfigureAwait(false) : null;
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
            if (!prepare)
            {
                var item = output.Where(line => line.Step == "update-item" && line.Status == "RESULT")
                    .Select(line => JsonSerializer.Deserialize<DriverUpdateOutcome>(line.Message))
                    .SingleOrDefault(i => i != null && ("WU:" + i.Identity).Equals(step.Id, StringComparison.OrdinalIgnoreCase));
                if (item is { Status: "à vérifier", Message: "Offre absente ou modifiée. Relancez l’analyse." }
                    && step.Component == UpdateComponent.Windows && ManualUpdateSummary.IsDefenderDefinition(step.Title)
                    && await DefenderCurrentAsync(token).ConfigureAwait(false))
                {
                    results.Add(new(step, true, item.RebootRequired, "Définitions Microsoft Defender déjà à jour.")
                        { VerifiedStatus = "à jour" });
                    continue;
                }
                results.Add(item is null
                    ? new(step, false, result.Reboot, result.Reboot ? "Redémarrage requis ; non lancée."
                        : "Aucune preuve WUA pour cette révision. Offre absente, modifiée ou installation interrompue. " + ReadableOutput(result.Message))
                        { VerifiedStatus = "à vérifier", WasUnavailable = true }
                    : new(step, item.Status is "mis à jour" or "à jour", item.RebootRequired, item.Message)
                        { VerifiedStatus = item.Status, WasSkipped = item.Status == "non lancée" });
                continue;
            }
            var lines = output.Where(line => line.Step == Token(step.Component)).ToArray();
            var succeeded = lines.Any(line => line.Status == "OK") && !lines.Any(line => line.Status is "FAILED" or "CANCELLED" or "UNAVAILABLE");
            var message = lines.Length == 0
                ? (output.Count == 0 ? ReadableOutput(result.Message) : string.Join("\n", output.Where(line => line.Step == "maintenance").Select(line => line.Message)))
                : string.Join("\n", lines.Select(line => line.Message).Distinct(StringComparer.Ordinal));
            message = WithoutProgressMessages(message);
            if (step.Component == UpdateComponent.Defender)
            {
                var after = await _probes.DefenderAsync(token).ConfigureAwait(false);
                succeeded &= after?.Current == true;
                message += " " + (after?.Describe(before) ?? "Vérification des signatures indisponible.");
            }
            results.Add(new(step, succeeded, result.Reboot, message));
        }
        return results;
    }

    private async Task<bool> DefenderCurrentAsync(CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        try { return (await _probes.DefenderAsync(token).ConfigureAwait(false))?.Current == true; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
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
