using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Virgil.Contracts.Diagnostic;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Diagnostic;
using Virgil.Core.Status;

namespace Virgil.App.ViewModels;

public sealed partial class DiagnosticViewModel : ObservableObject
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private readonly DiagnosticModule _module;
    private readonly TimeProvider _clock;
    private readonly ISystemStatusStore? _statusStore;
    private readonly IHardwareSensorProbe? _sensors;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private CancellationTokenSource? _presentation;
    private bool _visible, _minimized;
    private DiagnosticSnapshot? _snapshot;
    private IReadOnlyList<string> _sensorLines = Array.Empty<string>();
    private bool _isSummaryExpanded;
    private int _pointsToCheck;
    private IReadOnlyList<string> _criticalFindingTitles = Array.Empty<string>();
    private string _status = "Prêt à observer.";
    private DiagnosticProcessSort _sort = DiagnosticProcessSort.Cpu;
    private bool _descending = true;
    private IReadOnlyList<DiagnosticProcessRow> _processes = Array.Empty<DiagnosticProcessRow>();
    public DiagnosticViewModel(DiagnosticModule module, TimeProvider clock, IConfirmationService? confirmation = null,
        ISystemStatusStore? statusStore = null, IHardwareSensorProbe? sensors = null)
    {
        Operation = new LongOperationViewModel(() => _refreshCancellation?.Cancel(), clock);
        Operation.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(Operation.IsRunning) or nameof(Operation.IsVisible))
                OnPropertyChanged(nameof(IsOperationPanelShown));
        };
        _module = module;
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _confirmation = confirmation;
        _statusStore = statusStore;
        _sensors = sensors;
        RefreshCommand = new AsyncRelayCommand(() => { _module.InvalidateSignals(); return RefreshAsync(); });
    }
    private CancellationTokenSource? _refreshCancellation;
    public LongOperationViewModel Operation { get; }
    public bool IsSummaryExpanded
    {
        get => _isSummaryExpanded;
        private set
        {
            if (!SetProperty(ref _isSummaryExpanded, value)) return;
            OnPropertyChanged(nameof(IsSummaryCollapsed));
            OnPropertyChanged(nameof(SummaryToggleLabel));
            OnPropertyChanged(nameof(IsOperationPanelShown));
        }
    }
    public bool IsSummaryCollapsed => !IsSummaryExpanded;
    public string SummaryToggleLabel => IsSummaryExpanded ? "Masquer le récapitulatif" : "Afficher le récapitulatif";
    public bool IsOperationPanelShown => Operation.IsVisible && (Operation.IsRunning || IsSummaryExpanded);
    public string PointsToCheck => !_hasReading ? string.Empty : _pointsToCheck switch
    {
        0 => "Aucun point à vérifier",
        1 => "1 point à vérifier",
        _ => $"{_pointsToCheck.ToString(French)} points à vérifier"
    };
    public string CompactSummary => _hasReading ? $"{LastReading} · {Health} · {PointsToCheck}" : $"{LastReading} · {Health}";
    public IReadOnlyList<string> CriticalFindingTitles => _criticalFindingTitles;

    [RelayCommand]
    private void ToggleSummary() => IsSummaryExpanded = !IsSummaryExpanded;

    public IAsyncRelayCommand RefreshCommand { get; }
    public Task PresentationTask { get; private set; } = Task.CompletedTask;
    public bool IsRefreshing { get; private set; }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public DiagnosticSnapshot? Snapshot => _snapshot;
    public IReadOnlyList<string> SensorDetails => _sensorLines;
    public IReadOnlyList<DiagnosticProcessRow> Processes { get => _processes; private set => SetProperty(ref _processes, value); }
    public IReadOnlyList<string> CpuDetails => _snapshot is null ? Array.Empty<string>() : new[]
    {
        "Charge totale : " + DiagnosticDisplay.Percent(_snapshot.Cpu.TotalPercent),
        "Fréquence actuelle : " + DiagnosticDisplay.Number(_snapshot.Cpu.CurrentMhz, "MHz"),
        "Fréquence nominale : " + DiagnosticDisplay.Number(_snapshot.Cpu.NominalMhz, "MHz"),
        "Température : " + DiagnosticDisplay.Number(_snapshot.Cpu.TemperatureCelsius, "°C")
    }.Concat(_snapshot.Cpu.CorePercent.Select((v, i) =>
        $"Cœur logique {i + 1} : {DiagnosticDisplay.Percent(v)}")).ToArray();
    public IReadOnlyList<string> MemoryDetails => _snapshot is null ? Array.Empty<string>() : new[]
    {
        "Totale : " + DiagnosticDisplay.Bytes(_snapshot.Memory.TotalBytes),
        "Utilisée : " + DiagnosticDisplay.Bytes(_snapshot.Memory.UsedBytes),
        "En cache : " + DiagnosticDisplay.Bytes(_snapshot.Memory.CachedBytes),
        "Compressée : " + DiagnosticDisplay.Bytes(_snapshot.Memory.CompressedBytes),
        "Disponible : " + DiagnosticDisplay.Bytes(_snapshot.Memory.AvailableBytes),
        "Engagée : " + DiagnosticDisplay.Bytes(_snapshot.Memory.CommittedBytes)
    };
    public IReadOnlyList<string> DiskDetails => _snapshot?.Disks.Select(d => $"{d.Kind} {d.Id} — " +
        $"Lecture : {DiagnosticDisplay.Rate(d.ReadBytesPerSecond)} ; écriture : {DiagnosticDisplay.Rate(d.WriteBytesPerSecond)} ; " +
        $"réponse : {DiagnosticDisplay.Number(d.ResponseMilliseconds, "ms")} ; total : {DiagnosticDisplay.Bytes(d.TotalBytes)} ; " +
        $"libre : {DiagnosticDisplay.Bytes(d.FreeBytes)} ; santé : {DiagnosticDisplay.Text(d.Health)}").ToArray() ?? Array.Empty<string>();
    public IReadOnlyList<string> NetworkDetails => _snapshot?.Network.Select(n => $"{n.Id} ({n.Type}) — " +
        $"Envoi : {DiagnosticDisplay.Rate(n.SendBytesPerSecond)} ; réception : {DiagnosticDisplay.Rate(n.ReceiveBytesPerSecond)} ; " +
        $"lien : {DiagnosticDisplay.Number(n.LinkBitsPerSecond, "Mbit/s", 1_000_000)}").ToArray() ?? Array.Empty<string>();
    public IReadOnlyList<string> GpuDetails => _snapshot is null ? Array.Empty<string>() : _snapshot.Gpu.Count == 0
        ? new[] { "Indisponible : cartes graphiques et compteurs GPU non exposés par Windows" }
        : _snapshot.Gpu.Select(g => $"{g.Id} — Charge : {DiagnosticDisplay.Percent(g.LoadPercent)} ; " +
            $"VRAM dédiée utilisée : {DiagnosticDisplay.Bytes(g.DedicatedUsedBytes)} ; totale : {DiagnosticDisplay.Bytes(g.DedicatedTotalBytes)} ; " +
            $"température : {DiagnosticDisplay.Number(g.TemperatureCelsius, "°C")}").ToArray();

    public void SetPresentation(bool visible, bool minimized)
    {
        if (!visible) IsSummaryExpanded = false;
        _visible = visible;
        _minimized = minimized;
        if (!_visible || _minimized)
        {
            CancelConfirmation();
            var stoppedSession = _presentation;
            _presentation = null;
            stoppedSession?.Cancel();
            stoppedSession?.Dispose();
            return;
        }
        if (_presentation is not null) return;
        var session = new CancellationTokenSource();
        _presentation = session;
        PresentationTask = RunPresentationAsync(session, PresentationTask);
    }
    private async Task RunPresentationAsync(CancellationTokenSource session, Task previous)
    {
        try
        {
            // Reprise : attendre la fin effective de la lecture annulée avant de relire.
            await previous;
            if (ReferenceEquals(session, _presentation)) await RefreshAsync(waitForTurn: true);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
    }
    public Task RefreshAsync() => RefreshAsync(waitForTurn: false);
    private async Task RefreshAsync(bool waitForTurn)
    {
        var session = _presentation;
        if (session is null || session.IsCancellationRequested || !_visible || _minimized) return;
        var token = session.Token;
        if (waitForTurn) await _refreshGate.WaitAsync(token);
        else if (!await _refreshGate.WaitAsync(0)) return;
        var succeeded = false;
        try
        {
            using var refresh = CancellationTokenSource.CreateLinkedTokenSource(token);
            _refreshCancellation = refresh;
            token = refresh.Token;
            Operation.Start("Actualisation du diagnostic…", immediately: true);
            IsRefreshing = true;
            OnPropertyChanged(nameof(IsRefreshing));
            var findings = (DiagnosticFindings)await _module.ScanAsync(token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(session, _presentation)) return;
            var sensors = await ReadSensorsAsync(token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(session, _presentation)) return;
            _sensorLines = HardwareSensorEvaluator.Describe(sensors);
            _snapshot = findings.Snapshot;
            ApplyFindings(findings);
            _statusStore?.PublishDiagnostic(findings);
            Status = $"Mesuré à {_snapshot.CapturedAtUtc.ToLocalTime():HH:mm:ss} — aucune action sans votre validation";
            foreach (var name in new[] { nameof(Snapshot), nameof(CpuDetails), nameof(MemoryDetails), nameof(DiskDetails), nameof(NetworkDetails), nameof(GpuDetails), nameof(SensorDetails) })
                OnPropertyChanged(name);
            ApplySort();
            succeeded = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Status = "Actualisation annulée. Aucun résultat partiel publié."; }
        catch (Exception) { Status = "Indisponible : lecture Windows impossible. Utilisez « Actualiser le diagnostic » pour réessayer."; }
        finally
        {
            Operation.Complete(succeeded ? "Diagnostic actualisé." : Status);
            _refreshCancellation = null;
            IsRefreshing = false;
            OnPropertyChanged(nameof(IsRefreshing));
            _refreshGate.Release();
        }
    }
    private async Task<HardwareSensorRaw?> ReadSensorsAsync(CancellationToken token)
    {
        if (_sensors is null) return null;
        try { return await _sensors.ReadAsync(token).WaitAsync(token); }
        catch (Exception)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
    private readonly IConfirmationService? _confirmation;
    private IReadOnlyList<DiagnosticFindingRow> _findings = Array.Empty<DiagnosticFindingRow>();
    private IReadOnlyList<string> _top3 = Array.Empty<string>();
    private IReadOnlyList<string> _unavailable = Array.Empty<string>();
    private bool _hasReading;
    private string _lastReading = "Aucun relevé terminé pour le moment.";
    private IReadOnlyList<DiagnosticFindingRow> _topFindings = Array.Empty<DiagnosticFindingRow>();
    private string _pendingLoad = string.Empty;
    private string _health = "Note non calculée";
    private IReadOnlyList<string> _startup = Array.Empty<string>();
    private IMaintenanceAction? _pending;
    private ActionPreview? _preview;
    private CancellationTokenSource? _actionCancellation;
    private CancellationTokenSource? _previewCancellation;
    [ObservableProperty] private bool isValidationOpen;
    [ObservableProperty] private string validationTitle = string.Empty;
    [ObservableProperty] private string validationDetails = string.Empty;
    [ObservableProperty] private string validationSafety = string.Empty;
    public string Health => _health;
    public IReadOnlyList<string> Startup => _startup;
    public IReadOnlyList<string> Top3 => _top3;
    public string Top3Caption => !_hasReading
        ? "Constats disponibles après le premier relevé."
        : _top3.Count == 0 ? "Aucun problème détecté dans les signaux disponibles." : "À vérifier en priorité";
    public string LastReading => _lastReading;
    public IReadOnlyList<DiagnosticFindingRow> TopFindings => _topFindings;
    public string PendingLoad => _pendingLoad;
    public string PartialMeasure => _unavailable.Count switch
    {
        0 => string.Empty,
        1 => "Mesure partielle : 1 signal indisponible (liste dans les détails techniques).",
        var n => $"Mesure partielle : {n.ToString(CultureInfo.InvariantCulture)} signaux indisponibles (liste dans les détails techniques)."
    };
    public IReadOnlyList<string> Unavailable => _unavailable;
    public IReadOnlyList<DiagnosticFindingRow> Findings => _findings;
    public event Action<DiagnosticSuggestion>? NavigationRequested;
    public event Action? ProcessesRequested;
    public void ApplyFindings(DiagnosticFindings findings)
    {
        _health = $"Note de santé : {findings.Score.Value}/100" + (findings.Score.IsPartial ? $" — partielle ({findings.Score.FailedReadCount} lecture{(findings.Score.FailedReadCount > 1 ? "s" : "")} en échec)" : "");
        _top3 = findings.Top3.Select(i => i.Title + " : " + i.Description).ToArray();
        _unavailable = findings.Unavailable;
        _startup = findings.Signals.Startup.IsAvailable
            ? findings.Signals.Startup.Value.Select(entry => entry.Name + " — " + entry.Source + " · Impact : " +
                (entry.Impact.IsAvailable ? entry.Impact.Value : entry.Impact.Reason)).ToArray()
            : new[] { findings.Signals.Startup.Reason! };
        var actions = _module.GetActions(findings);
        _findings = findings.Issues.Select(issue => new DiagnosticFindingRow(issue, actions.Where(a =>
            a is DiagnosticCloseAction close && issue.Process?.ProcessId == close.ProcessId ||
            a is DiagnosticNavigationAction nav && issue.Suggestion == nav.Destination).ToArray(), PrepareActionAsync, ShowProcesses)).ToArray();
        _hasReading = true;
        _lastReading = "Dernier relevé à " + TimeZoneInfo.ConvertTime(findings.Snapshot.CapturedAtUtc, _clock.LocalTimeZone)
            .ToString("H' h 'mm", French);
        var points = _findings.Zip(findings.Issues, (row, issue) => (Row: row, issue.Severity))
            .Where(point => point.Severity > 0).ToArray();
        _pointsToCheck = points.Length;
        var top = points.Take(3).ToArray();
        _topFindings = top.Select(point => point.Row).ToArray();
        _criticalFindingTitles = top.Where(point => point.Severity >= 3).Select(point => point.Row.Title).ToArray();
        _pendingLoad = findings.PendingLoad;
        foreach (var name in new[] { nameof(Health), nameof(Top3), nameof(Top3Caption), nameof(Unavailable),
            nameof(Findings), nameof(Startup), nameof(LastReading), nameof(TopFindings), nameof(PartialMeasure), nameof(PendingLoad),
            nameof(PointsToCheck), nameof(CompactSummary), nameof(CriticalFindingTitles) })
            OnPropertyChanged(name);
    }
    public async Task PrepareActionAsync(IMaintenanceAction action)
    {
        if (IsValidationOpen || _actionCancellation is not null) return;
        try
        {
            using var previewCancellation = CancellationTokenSource.CreateLinkedTokenSource(_presentation?.Token ?? default);
            _previewCancellation = previewCancellation;
            var token = previewCancellation.Token;
            _preview = await action.PreviewAsync(token);
            token.ThrowIfCancellationRequested();
            _pending = action;
            ValidationTitle = _preview.Title;
            ValidationDetails = string.Join("\n", _preview.Targets.Concat(_preview.Parameters.Select(p => (p.Key switch { "ProcessId" => "PID", "Name" => "Nom", "Path" => "Emplacement", "StartedAt" => "Démarrage (UTC)", _ => "Paramètre" }) + " : " + p.Value)).Concat(_preview.Effects));
            ValidationSafety = action.RiskLevel == RiskLevel.Sensitive
                ? "Confirmation renforcée : fermeture forcée, perte possible de données non sauvegardées. Aucun autre processus ne sera fermé."
                : "Validation simple. Aucune fermeture forcée automatique. Aucun point de restauration requis pour un processus.";
            IsValidationOpen = true;
        }
        catch (OperationCanceledException) { Status = "Préparation annulée. Aucune action effectuée."; }
        catch { Status = "Impossible de préparer cette action. Aucune action effectuée."; }
        finally { _previewCancellation = null; }
    }
    [RelayCommand]
    private async Task ExecuteDecisionAsync()
    {
        var action = _pending;
        var preview = _preview;
        if (!IsValidationOpen || action is null || preview is null || _confirmation is null) return;
        IsValidationOpen = false;
        _pending = null;
        using var cancellation = new CancellationTokenSource();
        _actionCancellation = cancellation;
        try
        {
            var plan = _confirmation.Issue(preview, new ConfirmationConsent(RiskConfirmationPolicy.RequiredLevel(preview.RiskLevel), null));
            var result = await action.ExecuteAsync(plan, cancellation.Token);
            Status = result.WasRefused ? "Action refusée : " + result.RefusalReason
                : !result.Succeeded ? "Action incomplète : " + string.Join(" ; ", result.Errors.Concat(result.Effects))
                : string.Join(" ; ", result.Effects);
            if (result.Succeeded && action is DiagnosticNavigationAction navigation) NavigationRequested?.Invoke(navigation.Destination);
        }
        catch (OperationCanceledException) { Status = "Action annulée."; }
        catch (ConfirmationRefusedException) { Status = "Validation insuffisante. Aucune action effectuée."; }
        catch { Status = "Action impossible. Vérifiez l'état du programme puis actualisez."; }
        finally { _actionCancellation = null; _preview = null; }
    }
    [RelayCommand]
    public void CancelConfirmation()
    {
        IsValidationOpen = false;
        _pending = null;
        _preview = null;
        _previewCancellation?.Cancel();
        _actionCancellation?.Cancel();
    }
    public void Sort(DiagnosticProcessSort sort)
    {
        _descending = _sort == sort ? !_descending : sort != DiagnosticProcessSort.Name;
        _sort = sort;
        ApplySort();
    }
    public void ShowProcesses(DiagnosticProcessSort sort)
    {
        _sort = sort;
        _descending = true;
        ApplySort();
        ProcessesRequested?.Invoke();
    }
    private void ApplySort() => Processes = _snapshot is null ? Array.Empty<DiagnosticProcessRow>()
        : DiagnosticProcessOrdering.Sort(_snapshot.Processes, _sort, _descending).Select(p => new DiagnosticProcessRow(p)).ToArray();
}

public sealed class DiagnosticProcessRow(ProcessDiagnostic process)
{
    public string Name => process.Name;
    public int Pid => process.Pid;
    public string Cpu => DiagnosticDisplay.Percent(process.CpuPercent);
    public string Memory => DiagnosticDisplay.Bytes(process.PrivateBytes);
    public string WorkingSet => DiagnosticDisplay.Bytes(process.WorkingSetBytes);
    public string Disk => process.DiskBytesPerSecond.IsAvailable ? DiagnosticDisplay.Rate(process.DiskBytesPerSecond) : "Indisponible";
    public string Network => process.NetworkConnections.IsAvailable ? process.NetworkConnections.Value.ToString(CultureInfo.GetCultureInfo("fr-FR")) : process.NetworkConnections.Reason!;
    public string Publisher => DiagnosticDisplay.Text(process.Publisher);
    public string Path => DiagnosticDisplay.Text(process.Path);
    public string Explanation => process.Explanation;
}
public static class DiagnosticDisplay
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    public static string Number(DiagnosticValue<double> value, string unit, double divisor = 1) => value.IsAvailable
        ? (value.Value / divisor).ToString("0.##", French) + " " + unit : value.Reason!;
    public static string Percent(DiagnosticValue<double> value) => Number(value, "%");
    public static string Rate(DiagnosticValue<double> value) => Number(value, "Mo/s", 1024 * 1024);
    public static string Bytes(DiagnosticValue<double> value) => !value.IsAvailable ? value.Reason!
        : value.Value >= 1024 * 1024 * 1024 ? Number(value, "Go", 1024 * 1024 * 1024)
        : Number(value, "Mo", 1024 * 1024);
    public static string Text(DiagnosticValue<string> value) => value.IsAvailable ? value.Value : value.Reason!;
}

public sealed class DiagnosticFindingRow
{
    public DiagnosticFindingRow(DiagnosticIssue issue, IReadOnlyList<IMaintenanceAction> actions, Func<IMaintenanceAction, Task> prepare,
        Action<DiagnosticProcessSort>? showProcesses = null)
    {
        Title = issue.Title;
        Description = issue.Description;
        Recommendation = issue.Recommendation ?? issue.Suggestion switch
        {
            DiagnosticSuggestion.None when issue.Category == "disk" => "Action proposée : sauvegardez vos fichiers et faites contrôler le disque.",
            DiagnosticSuggestion.None when issue.Category == "load" => "Action proposée : regardez les programmes les plus gourmands dans la liste des processus, puis quittez ceux que vous n'utilisez pas.",
            DiagnosticSuggestion.None when issue.Category == "errors" => "Aucune action proposée : ces événements sont fréquents et le plus souvent sans gravité.",
            DiagnosticSuggestion.None => "Action proposée : vérifiez la ventilation et réduisez la charge.",
            DiagnosticSuggestion.StartupLater => "Modification du démarrage disponible plus tard (sauvegarde et point de restauration requis)",
            _ => "Choisissez une proposition ci-dessous, puis validez son aperçu."
        };
        Actions = actions.Select(a => new DiagnosticActionRow(a, prepare)).ToArray();
        ShowsProcesses = issue.Category == "load" && showProcesses is not null;
        ShowProcessesCommand = new RelayCommand(() =>
            showProcesses?.Invoke(issue.Id == "memory.load" ? DiagnosticProcessSort.Memory : DiagnosticProcessSort.Cpu));
    }
    public string Title { get; }
    public string Description { get; }
    public string Recommendation { get; }
    public IReadOnlyList<DiagnosticActionRow> Actions { get; }
    public bool ShowsProcesses { get; }
    public IRelayCommand ShowProcessesCommand { get; }
}
public sealed class DiagnosticActionRow(IMaintenanceAction action, Func<IMaintenanceAction, Task> prepare)
{
    public string Title => action is DiagnosticCloseAction close ? close.IsForced ? "Fermer de force…" : "Fermer proprement…"
        : action is DiagnosticNavigationAction nav && nav.Destination == DiagnosticSuggestion.Cleanup ? "Nettoyer…" : "Mettre à jour…";
    public IAsyncRelayCommand PrepareCommand { get; } = new AsyncRelayCommand(() => prepare(action));
}
