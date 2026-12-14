using Virgil.Core.Actions;
using Virgil.Core.Status;
using Virgil.Core.Operations;
using Virgil.Contracts.Actions;
using Virgil.App.Animation;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using Virgil.Core.Cleanup;
using Virgil.Core.Reports;
using Virgil.Core.Processes;
using Virgil.Contracts;

namespace Virgil.App.ViewModels;

public partial class CleanupViewModel : ObservableObject
{
    private readonly CleanupMaintenanceModule _module;
    private readonly ICleanupEstimateService? _estimator;
    private readonly ISystemStatusStore? _statusStore;
    public LongOperationViewModel Operation { get; }
    public ObservableCollection<CleanupCategoryItem> Categories { get; } = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAnalyzeVisible))]
    private bool hasCompletedAnalysis;
    public bool IsAnalyzeVisible => !HasCompletedAnalysis;
    public string Summary => $"{FormatBytes(Groups.SelectMany(g => g.Rows).Where(r => r.CanSelect).Sum(r => r.Preview.EligibleBytes))} récupérables · {Groups.SelectMany(g => g.Rows).Where(r => r.CanSelect).Sum(r => r.Preview.EligibleFileCount)} fichiers";
    public string SafetySummary => $"Sans risque : {FormatBytes(Groups.SelectMany(g => g.Rows).Where(r => r.CanSelect && r.CanGroupSelect && r.Preview.Definition.Group == CleanupGroup.Sur).Sum(r => r.Preview.EligibleBytes))} · À vérifier : {FormatBytes(Groups.SelectMany(g => g.Rows).Where(r => r.CanSelect && (!r.CanGroupSelect || r.Preview.Definition.Group != CleanupGroup.Sur)).Sum(r => r.Preview.EligibleBytes))}";

    public string SelectionSummary
    {
        get
        {
            var selected = Groups.SelectMany(group => group.Rows)
                .Where(row => row.CanSelect && row.IsSelected)
                .Select(row => row.Preview)
                .ToArray();
            var files = selected.Sum(preview => (long)preview.EligibleFileCount);
            var bytes = selected.Sum(preview => preview.EligibleBytes);
            var summary = $"Sélection : {selected.Length} zone(s) · {files} fichiers · {FormatBytes(bytes)}";
            return selected.Any(preview => preview.Definition.Id == CleanupZoneId.RecycleBin)
                ? summary + " · Corbeille incluse (suppression définitive)"
                : summary;
        }
    }

    public ObservableCollection<CleanupGroupItem> Groups { get; } = new();
    public bool CanAcceptReview => Review?.HasSelection ?? true;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAcceptReview))] private bool requiresCriticalConfirmation;

    private readonly QuarantineService? _quarantine;
    public ObservableCollection<QuarantineItemViewModel> QuarantineItems { get; private set; } = new();
    [ObservableProperty] private bool hasExpiredQuarantine;
    [ObservableProperty] private string expiredQuarantineLabel = string.Empty;
    private readonly List<CleanupZonePreview> _lastPreview = new();
    private CleanupStorageAnalysis? _lastStorageAnalysis;
    private CleanupScanInfo? _lastEstimate;
    private readonly IConfirmationService _confirmationService;
    private readonly IReportHistoryService _reportHistoryService;
    private CancellationTokenSource? _operationCancellation;
    private TaskCompletionSource<CleanupZoneDecision>? _activeDecision;
    public CleanupReviewViewModel? Review { get; private set; }
    private CleanupSessionReport? _lastReport;
    private bool _operationInProgress;
    private int _operationGeneration;
    private IDisposable? _operationProgress;

    private readonly IProcessRunner _processRunner;

    public CleanupViewModel(
        CleanupMaintenanceModule module,
        IProcessRunner processRunner,
        IReportHistoryService reportHistoryService,
        IConfirmationService confirmationService, QuarantineService? quarantine = null,
        ICleanupEstimateService? estimator = null, ISystemStatusStore? statusStore = null)
    {
        Operation = new LongOperationViewModel(CancelActiveOperation);
        Operation.HumourAllowed = false;
        VirgilMessageRequested += message => Operation.Commentary = message.Split('\n')[0];
        _confirmationService = confirmationService;
        _estimator = estimator;
        _statusStore = statusStore;
        _quarantine = quarantine;
        _module = module ?? throw new ArgumentNullException(nameof(module));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _reportHistoryService = reportHistoryService ?? throw new ArgumentNullException(nameof(reportHistoryService));
        Entries.Add(new CleanupTextCardItem("Lancez une analyse des zones pour afficher les fichiers temporaires éligibles. Aucune suppression ne démarre depuis le scan."));
    }

    public ObservableCollection<object> Entries { get; private set; } = new();
    public IReadOnlyList<CleanupInfoSection> AdditionalSections { get; private set; } = [];
    [ObservableProperty] private string statusText = "Aucune analyse nettoyage lancée.";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isBusy;
    public bool IsIdle => !IsBusy;
    [ObservableProperty] private bool isAnalyzeEnabled = true;
    [ObservableProperty] private bool isLaunchCleanupEnabled;
    [ObservableProperty] private bool isAdvancedCleanupEnabled;
    [ObservableProperty] private bool isReviewManualEnabled;
    [ObservableProperty] private bool isReportButtonEnabled;
    [ObservableProperty] private bool isReturnHomeEnabled = true;
    [ObservableProperty] private bool isValidationOpen;
    [ObservableProperty] private string validationTitle = "VALIDATION REQUISE";
    [ObservableProperty] private string validationReason = string.Empty;
    [ObservableProperty] private string validationRoot = string.Empty;
    [ObservableProperty] private string validationMetrics = string.Empty;
    [ObservableProperty] private string validationEffect = string.Empty;
    [ObservableProperty] private string validationNotTouched = string.Empty;
    [ObservableProperty] private string validationNatureSummary = string.Empty;
    [ObservableProperty] private string validationWarning = string.Empty;
    [ObservableProperty] private string criticalConfirmationNotice = string.Empty;

    public const string PersonalNotice = "Dossier personnel inclus : ces fichiers seront supprimés définitivement. Vérifiez l'arbre puis répondez OUI.";
    public const string WindowsOldNotice = "Windows.old inclus : l'ancienne installation de Windows sera supprimée définitivement et vous ne pourrez plus revenir à la version précédente de Windows. Tout ce qui reste dans Windows.old, y compris les anciens fichiers personnels de Windows.old\\Users, sera perdu : récupérez-les avant. Répondez OUI seulement si vous en êtes sûr.";
    public const string PersonalAndWindowsOldNotice = "Dossier personnel et Windows.old inclus : ces fichiers seront supprimés définitivement et vous ne pourrez plus revenir à la version précédente de Windows. Tout ce qui reste dans Windows.old, y compris les anciens fichiers personnels de Windows.old\\Users, sera perdu : récupérez-les avant. Vérifiez l'arbre puis répondez OUI.";
    private const string ComponentStoreWarning = "Anciennes mises à jour Windows : l'outil DISM peut durer de longues minutes, parfois plus d'une heure, et ne s'interrompt pas. N'éteignez pas et ne redémarrez pas le PC avant la fin.";
    private const string WindowsOldWarning = "Windows.old : suppression définitive de l'ancienne installation. Vous ne pourrez plus revenir à la version précédente de Windows. Tout ce qui reste dans Windows.old, y compris les anciens fichiers personnels de Windows.old\\Users, sera perdu : récupérez-les avant. Confirmez par OUI.";

    public static string CriticalNoticeFor(IReadOnlyList<CleanupZonePreview> zones)
    {
        var personal = zones.Any(p => p.Definition.Id != CleanupZoneId.RecycleBin &&
            (p.Definition.IsPersonalFolder || p.Candidates.Any(c => c.IsPersonalFolder)));
        var old = zones.Any(p => p.Definition.Id == CleanupZoneId.WindowsOld);
        return old ? personal ? PersonalAndWindowsOldNotice : WindowsOldNotice : PersonalNotice;
    }

    private static string BuildSelectionWarning(IReadOnlyList<CleanupZonePreview> selected, bool critical)
    {
        var warning = selected.Any(p => p.Definition.Id == CleanupZoneId.RecycleBin)
            ? "Corbeille : vidage irréversible via l'API Windows dès « CONFIRMER LA SÉLECTION »." : "Fichiers : suppression définitive, aucune restauration possible.";
        if (selected.Any(p => p.Definition.Id == CleanupZoneId.WindowsComponentStore))
            warning += "\n" + ComponentStoreWarning;
        if (selected.Any(p => p.Definition.Id == CleanupZoneId.WindowsOld))
            warning += "\n" + WindowsOldWarning;
        if (critical && selected.Any(p => p.Definition.IsPersonalFolder || p.Candidates.Any(c => c.IsEligible && c.IsPersonalFolder)))
            warning += "\nDossier personnel : suppression définitive, confirmez par OUI après vérification.";
        return warning;
    }

    [ObservableProperty] private string executeZoneLabel = "EXÉCUTER";
    [ObservableProperty] private bool isReportOpen;
    [ObservableProperty] private string reportText = string.Empty;
    [ObservableProperty] private VirgilCoreState miniCoreState = VirgilCoreState.Idle;
    [ObservableProperty] private VirgilCoreState validationCoreState = VirgilCoreState.Idle;
    [ObservableProperty] private VirgilCoreState reportCoreState = VirgilCoreState.Idle;

    public event Action<string>? VirgilMessageRequested;

    public event Action<VirgilCoreState, string>? VirgilStateRequested;

    public event EventHandler? ReturnHomeRequested;

    public event EventHandler? ReportPersisted;

    public void CancelActiveOperation()
    {
        _operationCancellation?.Cancel();
        CompleteDecision(CleanupZoneDecision.CancelAll);
    }

    public bool TryCloseOverlay()
    {
        if (IsReportOpen)
        {
            HideReport();
            return true;
        }

        if (IsValidationOpen)
        {
            CompleteDecision(CleanupZoneDecision.Skip);
            return true;
        }

        if (_operationInProgress)
        {
            CancelActiveOperation();
            VirgilMessageRequested?.Invoke("Annulation demandée.\nOpération en cours d'arrêt.");
            return true;
        }

        return false;
    }

    [RelayCommand]
    private Task InitializeQuarantineAsync() => RefreshQuarantineAsync();

    [RelayCommand]
    private async Task RefreshQuarantineAsync()
    {
        if (_quarantine is null || !BeginOperation("Lecture de la quarantaine…")) return;
        try
        {
            await LoadQuarantineAsync(_operationCancellation!.Token);
            StatusText = "Quarantaine actualisée.";
        }
        catch (OperationCanceledException) { StatusText = "Lecture de la quarantaine annulée."; }
        catch { StatusText = "Lecture de la quarantaine impossible."; }
        finally { EndOperation(); }
    }

    private async Task LoadQuarantineAsync(CancellationToken cancellationToken)
    {
        if (_quarantine is null) return;
        var items = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = _quarantine.UtcNow;
            var result = _quarantine.List().Select(entry => new QuarantineItemViewModel(entry, now)).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        QuarantineItems = new ObservableCollection<QuarantineItemViewModel>(items);
        OnPropertyChanged(nameof(QuarantineItems));
        var expired = items.Where(item => item.IsExpired).ToArray();
        HasExpiredQuarantine = expired.Length > 0;
        ExpiredQuarantineLabel = $"Effacer les éléments expirés ({expired.Length}, {FormatBytes(expired.Sum(item => item.Entry.SizeBytes))})";
    }

    [RelayCommand]
    private Task RestoreQuarantineAsync() => RunQuarantineAsync(false);

    [RelayCommand]
    private Task PurgeQuarantineAsync() => RunQuarantineAsync(true);

    [RelayCommand]
    private Task PurgeExpiredQuarantineAsync() => RunQuarantineAsync(true, expiredOnly: true);

    private async Task RunQuarantineAsync(bool purge, bool expiredOnly = false)
    {
        if (_quarantine is null || !BeginOperation("Quarantaine")) return;
        try
        {
            var selection = QuarantineItems.Where(item => item.IsSelected).Select(item => item.Entry).ToArray();
            if (selection.Length == 0 && purge) selection = QuarantineItems.Select(item => item.Entry).ToArray();
            if (!expiredOnly && selection.Length == 0) { StatusText = "Sélectionnez les éléments à restaurer."; return; }
            var action = expiredOnly ? await Task.Run(() => _quarantine.GetExpiredPurgeAction(), _operationCancellation!.Token)
                : purge ? _quarantine.Purge(selection) : _quarantine.Restore(selection);
            if (action is null) { StatusText = "Aucun élément expiré à effacer."; return; }
            var preview = await action.PreviewAsync(_operationCancellation!.Token);
            RequiresCriticalConfirmation = false;
            CriticalConfirmationNotice = string.Empty;
            ValidationNatureSummary = string.Empty;
            ValidationTitle = expiredOnly ? "Effacer les éléments expirés" : preview.Title;
            ValidationReason = "Éléments sélectionnés dans la quarantaine";
            ValidationRoot = string.Join("\n", preview.Targets);
            ValidationMetrics = $"{preview.Parameters["Count"]} fichiers ({FormatBytes(long.Parse(preview.Parameters["Bytes"], System.Globalization.CultureInfo.InvariantCulture))})";
            ValidationEffect = string.Join("\n", preview.Effects);
            ValidationNotTouched = "Les éléments hors sélection restent inchangés. Aucun écrasement.";
            ValidationWarning = purge ? "Cette suppression est irréversible." : "Taille et SHA-256 vérifiés avant et après déplacement.";
            ExecuteZoneLabel = expiredOnly ? "EFFACER LES ÉLÉMENTS EXPIRÉS" : purge ? "VIDER LA QUARANTAINE MAINTENANT" : "RESTAURER";
            OnPropertyChanged(nameof(CanAcceptReview));
            var decision = new TaskCompletionSource<CleanupZoneDecision>();
            _activeDecision = decision;
            IsValidationOpen = true;
            using var registration = _operationCancellation.Token.Register(() => CompleteDecision(CleanupZoneDecision.CancelAll));
            if (await decision.Task != CleanupZoneDecision.Execute) return;
            var plan = _confirmationService.Issue(preview, new ConfirmationConsent(ConfirmationLevel.Reinforced, null));
            var result = await Task.Run(() => action.ExecuteAsync(plan, _operationCancellation.Token), _operationCancellation.Token);
            StatusText = result.WasRefused ? result.RefusalReason! : result.Succeeded ? "Quarantaine : opération terminée et vérifiée." : string.Join("\n", result.Errors);
        }
        catch (OperationCanceledException) { StatusText = "Opération annulée."; }
        catch { StatusText = "Opération de quarantaine impossible."; }
        finally
        {
            try { await LoadQuarantineAsync(CancellationToken.None); }
            catch { StatusText += " Lecture de la quarantaine impossible."; }
            EndOperation();
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        if (!IsIdle) return;
        foreach (var row in Groups.SelectMany(g => g.Rows))
            if (CleanupSelectionPolicy.IsIncludedInSelectAll(row.Preview)) row.IsSelected = true;
        UpdateCommandState();
    }

    [RelayCommand]
    private void DeselectAll()
    {
        if (!IsIdle) return;
        foreach (var row in Groups.SelectMany(g => g.Rows)) row.IsSelected = false;
        UpdateCommandState();
    }

    [RelayCommand]
    private Task LaunchCleanupSafeAsync() => LaunchSelectionAsync();

    [RelayCommand]
    private Task LaunchCleanupAdvancedAsync() => LaunchSelectionAsync();

    [RelayCommand]
    private void ReviewManual()
    {
        var count = _lastStorageAnalysis?.Items.Count ?? 0;
        VirgilMessageRequested?.Invoke(count == 0
            ? "Aucun élément personnel volumineux détecté dans les emplacements analysés."
            : $"Éléments volumineux détectés : {count}.\nIls semblent personnels ou ambigus. Virgil ne les supprimera pas automatiquement.");
    }

    [RelayCommand]
    private void ViewReport() => ShowReport();

    [RelayCommand]
    private void ReturnHome() => ReturnHomeRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ExecuteDecision() => CompleteDecision(CleanupZoneDecision.Execute);

    [RelayCommand]
    private void SkipDecision() => CompleteDecision(CleanupZoneDecision.Skip);

    [RelayCommand]
    private void CancelDecision() => CompleteDecision(CleanupZoneDecision.CancelAll);

    [RelayCommand]
    private void CloseReport() => HideReport();

    [RelayCommand]
    private async Task AnalyzeZonesAsync()
    {
        if (!BeginOperation("Analyse des zones autorisées."))
        {
            return;
        }

        try
        {
            _lastPreview.Clear();
            StatusText = "Analyse en cours.";
            RequestVirgilState(VirgilCoreState.Scanning, "NETTOYAGE");
            VirgilMessageRequested?.Invoke("Analyse des zones de nettoyage initialisée.");

            var progress = CreateProgress();
            var token = _operationCancellation!.Token;
            var findings = await Task.Run(async () => _estimator is null
                ? (CleanupFindings)await _module.ScanAsync(progress, token).ConfigureAwait(false)
                : await _estimator.EstimateAsync(progress, token).ConfigureAwait(false), token);
            _statusStore?.PublishCleanup(findings.Analysis);
            _lastEstimate = CleanupEstimateService.Summarize(findings.Analysis);
            var groups = await Task.Run(() => Enum.GetValues<CleanupGroup>()
                .Select(group => new CleanupGroupItem(group, findings.Analysis.Zones.Where(p => p.Definition.Group == group))).ToArray(), token);
            _lastStorageAnalysis = findings.Analysis.Storage;
            _lastPreview.AddRange(findings.Analysis.Zones);
            foreach (var zone in _lastPreview)
                Operation.SetStep(zone.Definition.Id.ToString(), zone.Definition.DisplayName, "Terminée",
                    $"{zone.EligibleFileCount} fichiers éligibles ; aucune modification.");
            RebuildSelection(groups);
            await RenderPreviewsAsync();
            UpdateCommandState();
            HasCompletedAnalysis = true;
            StatusText = "Prévisualisation disponible. Validation par zone requise.";
            RequestVirgilState(VirgilCoreState.Success, "PRÊT");
            AnnouncePreviewResult();
        }
        catch (OperationCanceledException)
        {
            HasCompletedAnalysis = false;
            StatusText = "Analyse annulée.";
            RequestVirgilState(VirgilCoreState.Idle, "REPOS");
            VirgilMessageRequested?.Invoke("Nettoyage interrompu.\nLes zones restantes n'ont pas été modifiées.");
        }
        catch
        {
            HasCompletedAnalysis = false;
            StatusText = "Analyse nettoyage indisponible.";
            RequestVirgilState(VirgilCoreState.Error, "ERREUR");
            VirgilMessageRequested?.Invoke("Analyse nettoyage indisponible.\nAucune action effectuée.");
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task LaunchSelectionAsync()
    {
        var selected = Groups.SelectMany(g => g.Rows).Where(r => r.CanSelect && r.IsSelected).Select(r => r.Preview).ToList();
        if (selected.Count == 0)
        {
            VirgilMessageRequested?.Invoke(Groups.SelectMany(group => group.Rows).Any(row => row.CanSelect)
                ? "Rien n'est coché.\nCochez au moins un élément à nettoyer."
                : "Aucune zone éligible.\nRelancez une analyse.");
            return;
        }
        if (selected.Any(zone => DateTimeOffset.UtcNow - zone.GeneratedAt > CleanupExecutionService.PreviewValidity))
        {
            HasCompletedAnalysis = false;
            StatusText = "Analyse expirée : relancez l'analyse avant de nettoyer.";
            VirgilMessageRequested?.Invoke(StatusText);
            return;
        }
        if (!BeginOperation("Nettoyage guidé en attente de validation.")) return;
        foreach (var zone in selected)
            Operation.SetStep(zone.Definition.Id.ToString(), zone.Definition.DisplayName, "Non lancée");
        var startedAt = DateTimeOffset.Now;
        var results = new List<CleanupStepResult>();
        var sessionErrors = new List<string>();
        var executionStarted = false;
        try
        {
            var action = _module.Select(selected, CreateProgress());
            var preview = await action.PreviewAsync(_operationCancellation!.Token);
            ValidationTitle = preview.Title;
            ValidationReason = "Sélection complète — " + string.Join(", ", selected.Select(p => p.Definition.DisplayName).Distinct());
            ValidationRoot = string.Join("\n", preview.Targets);
            ValidationMetrics = $"Taille totale : {FormatBytes(selected.Sum(p => p.EligibleBytes))}\nNombre de fichiers : {preview.Parameters["Files"]}\nÉléments sensibles : {preview.Parameters["Sensitive"]}\n" +
                string.Join("\n", Groups.Select(g => g.Title + " : " + preview.Parameters[g.Group.ToString()]));
            ValidationEffect = string.Join("\n", preview.Effects);
            ValidationNatureSummary = preview.Parameters["NatureSummary"];
            ValidationNotTouched = "Clés de registre en lecture seule. Fichiers hors sélection conservés. Les dossiers de restes vidés peuvent être supprimés.";
            RequiresCriticalConfirmation = preview.RiskLevel == RiskLevel.Critical;
            CriticalConfirmationNotice = RequiresCriticalConfirmation ? CriticalNoticeFor(selected) : string.Empty;
            ValidationWarning = BuildSelectionWarning(selected, RequiresCriticalConfirmation);
            ExecuteZoneLabel = "CONFIRMER LA SÉLECTION";
            ValidationCoreState = VirgilCoreState.SensitiveAction;
            RequestVirgilState(VirgilCoreState.SensitiveAction, "VALIDATION");
            var review = new CleanupReviewViewModel(Categories, selected);
            Review = review;
            review.PropertyChanged += OnReviewSelectionChanged;
            OnPropertyChanged(nameof(Review));
            OnPropertyChanged(nameof(CanAcceptReview));
            var decision = new TaskCompletionSource<CleanupZoneDecision>();
            _activeDecision = decision;
            IsValidationOpen = true;
            VirgilMessageRequested?.Invoke("Validation requise. Sélection complète, aucun effet avant confirmation.");
            using var registration = _operationCancellation.Token.Register(() => CompleteDecision(CleanupZoneDecision.CancelAll));
            var choice = await decision.Task;
            review.PropertyChanged -= OnReviewSelectionChanged;
            Review = null;
            if (choice == CleanupZoneDecision.Execute)
            {
                var reduced = review.BuildSelection();
                if (reduced.Count == 0)
                    choice = CleanupZoneDecision.CancelAll;
                else if (reduced.Count != selected.Count || reduced.Where((zone, index) => !ReferenceEquals(zone, selected[index])).Any())
                {
                    selected = reduced.ToList();
                    action = _module.Select(selected, CreateProgress());
                    preview = await action.PreviewAsync(_operationCancellation.Token);
                    RequiresCriticalConfirmation = preview.RiskLevel == RiskLevel.Critical;
                    CriticalConfirmationNotice = RequiresCriticalConfirmation ? CriticalNoticeFor(selected) : string.Empty;
                    ValidationWarning = BuildSelectionWarning(selected, RequiresCriticalConfirmation);
                }
            }
            if (choice == CleanupZoneDecision.Execute)
            {
                ConfirmedPlan? plan = null;
                try
                {
                    var level = RiskConfirmationPolicy.RequiredLevel(preview.RiskLevel);
                    plan = _confirmationService.Issue(preview, new ConfirmationConsent(level,
                        level == ConfirmationLevel.Critical ? ConfirmationService.ExpectedCriticalText(preview) : null));
                }
                catch (ConfirmationRefusedException) { choice = CleanupZoneDecision.CancelAll; }

                if (plan is not null)
                {
                    var outcome = (CleanupSelectionActionResult)await Task.Run(
                        () =>
                        {
                            executionStarted = true;
                            return action.ExecuteAsync(plan, _operationCancellation.Token);
                        }, _operationCancellation.Token);
                    results.AddRange(outcome.Selection.Steps);
                    if (outcome.WasRefused)
                    {
                        executionStarted = false;
                        sessionErrors.Add(outcome.RefusalReason!);
                    }
                }
            }
            if (choice != CleanupZoneDecision.Execute)
            {
                results.AddRange(selected.Select(p => choice == CleanupZoneDecision.Skip ? _module.SkipZone(p) : _module.CancelZone(p)));
                if (choice == CleanupZoneDecision.CancelAll) sessionErrors.Add("Session annulée par l'utilisateur.");
            }
        }
        catch (OperationCanceledException)
        {
            HasCompletedAnalysis = false;
            sessionErrors.Add("Session annulée.");
        }
        catch { sessionErrors.Add("Erreur pendant le nettoyage guidé."); }
        finally
        {
            if (executionStarted) HasCompletedAnalysis = false;
            try { await LoadQuarantineAsync(CancellationToken.None); }
            catch { sessionErrors.Add("Lecture de la quarantaine impossible."); }
            var storage = _lastStorageAnalysis;
            _lastReport = _module.CreateReport(startedAt, results, sessionErrors) with
            {
                EstimatedBytes = selected.Sum(preview => preview.EligibleBytes),
                ReviewItems = storage?.ReviewItemCount ?? 0,
                ReviewBytes = storage?.ReviewBytes ?? 0,
                ProtectedItems = storage?.ProtectedItemCount ?? 0,
                AdvancedRefused = results.Count(result => result.Zone.Classification == CleanupClassification.AdvancedCleanable && result.Status == CleanupStepStatus.Skipped),
                LockedFilesIgnored = results.Sum(result => result.ErrorFiles),
                ReparsePointsIgnored = _lastPreview.SelectMany(preview => preview.Errors).Count(error => FrenchDisplayLabels.ContainsReanalysis(error)),
                RefusedPaths = _lastPreview.SelectMany(preview => preview.Errors).Where(error => error.Contains("refus", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            };
            await PersistReportAsync(ReportMapper.FromCleanup(_lastReport, _lastPreview.Count));
            IsReportButtonEnabled = true;
            PruneAfterExecution(results);
            await RenderPreviewsAsync();
            CompleteSessionState(_lastReport);
            foreach (var result in _lastReport.Results)
                Operation.SetStep(result.Zone.Id.ToString(), result.Zone.DisplayName, CleanupResultStatus(result.Status),
                    SystemCleanupZones.Handles(result.Zone.Id)
                        ? result.SpaceSummary ?? "Espace libéré non mesuré : espace libre du disque système indisponible."
                        : $"{CleanupDeletionSummary.Files(result.DeletedFiles)} ; {result.SkippedFiles + result.ErrorFiles} non traités.");
            foreach (var zone in selected.Where(zone => !_lastReport.Results.Any(result => result.Zone.Id == zone.Definition.Id)))
                Operation.SetStep(zone.Definition.Id.ToString(), zone.Definition.DisplayName, "Non lancée", "Aucun résultat confirmé pour cette zone.");
            StatusText = (IsCancellationReport(_lastReport) ? "Nettoyage interrompu." : (HasBlockingFailure(_lastReport) || _lastReport.Results.Any(result => result.Zone.Id == CleanupZoneId.RecycleBin && result.Status == CleanupStepStatus.Failed)) ? "Nettoyage terminé avec erreurs." : NoDeletionMessage(_lastReport) ?? "Nettoyage terminé.")
                + $"\n{_lastReport.Results.Count(result => result.Status == CleanupStepStatus.Completed)} zones traitées. " + StatusText
                + $"\n{selected.Count - _lastReport.Results.Count(result => result.Status == CleanupStepStatus.Completed)} zones non terminées ; {_lastReport.ErrorFiles} fichiers en erreur."
                + (results.Any(result => result.Zone.Id == CleanupZoneId.SoftwareLeftovers && result.Items.Any(item =>
                    item is { Result: CleanupItemResult.Deleted } && (string.Equals(item.Path, result.Zone.RootPath, StringComparison.OrdinalIgnoreCase) ||
                        result.Zone.RemnantZones.Any(zone => string.Equals(zone.RootPath, item.Path, StringComparison.OrdinalIgnoreCase)))))
                    ? " Fichiers hors sélection conservés." : " Fichiers hors sélection et racines conservés.");
            var keptRemnants = results.Where(IsKeptRemnant)
                .GroupBy(result => result.Zone.SoftwareName ?? result.Zone.DisplayName, StringComparer.OrdinalIgnoreCase);
            foreach (var remnant in keptRemnants)
                StatusText += $"\n{remnant.Key} — {KeptRemnantSummary(remnant)}";
            AnnounceSessionEnd(_lastReport);
            EndOperation(IsCancellationReport(_lastReport));
            ShowReport();
        }
    }

    private async Task PersistReportAsync(ReportEntry report)
    {
        var result = await _reportHistoryService.SaveAsync(report, CancellationToken.None).ConfigureAwait(true);
        if (!result.Success || !string.IsNullOrWhiteSpace(result.ReadableError))
        {
            VirgilMessageRequested?.Invoke(result.ReadableError ?? "Historique local indisponible. Rapport conservé en mémoire.");
        }

        if (result.Success)
        {
            ReportPersisted?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool BeginOperation(string status)
    {
        if (_operationInProgress)
        {
            VirgilMessageRequested?.Invoke("Opération déjà en cours.");
            return false;
        }

        _operationInProgress = true;
        _operationGeneration++;
        _operationCancellation = new CancellationTokenSource();
        StatusText = status;
        SetButtonsEnabled(false);
        IsBusy = true;
        Operation.Start(status);
        return true;
    }

    private void EndOperation(bool wasCancelled = false)
    {
        var cancelled = wasCancelled || _operationCancellation?.IsCancellationRequested == true;
        _operationProgress?.Dispose();
        _operationProgress = null;
        _operationInProgress = false;
        _operationGeneration++;
        _operationCancellation?.Dispose();
        _operationCancellation = null;
        IsBusy = false;
        Operation.Complete(StatusText, cancelled);
        SetButtonsEnabled(true);
        UpdateCommandState();
    }

    private void SetButtonsEnabled(bool enabled)
    {
        IsAnalyzeEnabled = enabled;
        IsLaunchCleanupEnabled = enabled && HasSelection();
        IsAdvancedCleanupEnabled = enabled && HasSelection();
        IsReviewManualEnabled = enabled && (_lastStorageAnalysis?.Items.Count ?? 0) > 0;
        IsReportButtonEnabled = enabled && _lastReport is not null;
        IsReturnHomeEnabled = true;
    }

    private void UpdateCommandState()
    {
        IsLaunchCleanupEnabled = !_operationInProgress && HasSelection();
        IsAdvancedCleanupEnabled = !_operationInProgress && HasSelection();
        IsReviewManualEnabled = !_operationInProgress && (_lastStorageAnalysis?.Items.Count ?? 0) > 0;
        IsReportButtonEnabled = !_operationInProgress && _lastReport is not null;
    }

    private IProgress<CleanupProgress> CreateProgress()
    {
        var generation = _operationGeneration;
        var operation = new ThrottledOperationProgress(new Progress<OperationProgress>(progress =>
        {
            if (!_operationInProgress || generation != _operationGeneration) return;
            Operation.Report(progress);
            // Le panneau porte la progression ; un message différé ne remplace pas le résultat final.
        }));
        _operationProgress?.Dispose();
        _operationProgress = operation;
        var steps = new CleanupStepProgress(progress =>
        {
            if (!_operationInProgress || generation != _operationGeneration || Operation.IsCancelling || progress.ZoneId is not { } id) return;
            var title = _lastPreview.FirstOrDefault(zone => zone.Definition.Id == id)?.Definition.DisplayName ?? progress.Message;
            foreach (var item in Operation.Steps.Where(item => item.Key != id.ToString() && item.Status == "En cours"))
                item.Status = "Terminée";
            Operation.SetStep(id.ToString(), title, "En cours", progress.TotalFiles > 0
                ? $"{progress.ProcessedFiles}/{progress.TotalFiles} fichiers ; {CleanupDeletionSummary.Files(progress.DeletedFiles)}, {progress.SkippedFiles + progress.ErrorFiles} ignorés."
                : progress.Message);
        });
        return new CleanupProgressAdapter(operation, steps);
    }

    private static string CleanupResultStatus(CleanupStepStatus status) => status switch
    {
        CleanupStepStatus.Completed => "Terminée",
        CleanupStepStatus.Cancelled => "Annulée",
        CleanupStepStatus.Skipped => "Non lancée",
        CleanupStepStatus.Expired => "Non lancée — analyse expirée",
        _ => "En échec"
    };

    private sealed class CleanupStepProgress(Action<CleanupProgress> report) : IProgress<CleanupProgress>
    {
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;
        public void Report(CleanupProgress value)
        {
            // WPF sérialise sur son contexte ; sans contexte, terminer la notification
            // avant de rendre la main au producteur évite les cartes tardives concurrentes.
            if (_context is null || SynchronizationContext.Current == _context) report(value);
            else _context.Post(_ => report(value), null);
        }
    }

    private sealed class CleanupProgressAdapter(IOperationProgress target, IProgress<CleanupProgress> steps) : IProgress<CleanupProgress>
    {
        public void Report(CleanupProgress progress)
        {
            steps.Report(progress);
            var message = progress.TotalFiles > 0
                ? $"{progress.Message} : {progress.ProcessedFiles}/{progress.TotalFiles} fichiers — {CleanupDeletionSummary.Files(progress.DeletedFiles)}, {FormatBytes(progress.DeletedBytes)} libérés, {progress.SkippedFiles + progress.ErrorFiles} ignorés"
                : progress.Percent.HasValue ? $"{progress.Step} — {progress.Percent.Value}%" : progress.Step;
            target.Report(new OperationProgress(progress.Step, progress.ProcessedFiles, progress.TotalFiles, progress.Percent, message));
        }
    }

    private async Task<CleanupZoneDecision> AskZoneDecisionAsync(
        CleanupZonePreview preview,
        CancellationToken cancellationToken)
    {
        var decision = new TaskCompletionSource<CleanupZoneDecision>();
        _activeDecision = decision;
        ShowValidation(preview);

        using var registration = cancellationToken.Register(() => CompleteDecision(CleanupZoneDecision.CancelAll));
        return await decision.Task.ConfigureAwait(true);
    }

    private void ShowValidation(CleanupZonePreview preview)
    {
        ValidationTitle = preview.Definition.RequiresReinforcedConfirmation
            ? preview.Definition.Id == CleanupZoneId.RecycleBin
                ? "VIDER LA CORBEILLE - CONFIRMATION RENFORCÉE"
                : "NETTOYAGE AVANCÉ - CONFIRMATION RENFORCÉE"
            : "NETTOYAGE SÛR - VALIDATION REQUISE";
        ValidationReason = $"Zone : {preview.Definition.DisplayName}\n{preview.Definition.Description}";
        ValidationRoot = LogicalRootLabel(preview.Definition.Id);
        ValidationMetrics = string.Join("\n", new[]
        {
            $"Taille : {FormatBytes(preview.EligibleBytes)}",
            $"Fichiers : {preview.EligibleFileCount}",
            $"Âge minimal : {FormatAge(preview.Definition.MinimumAge)}",
            $"Risque : {RiskLabel(preview.Definition.RiskLevel)}"
        });
        ValidationEffect = preview.Definition.Id == CleanupZoneId.RecycleBin
            ? $"{preview.Definition.Effect}\nSuppression définitive après confirmation de cette zone uniquement."
            : string.Join("\n", CleanupActionPreviewFactory.Create(preview).Effects);
        ValidationNotTouched = preview.Definition.NotTouched;
        ValidationWarning = preview.Definition.Warning;
        ExecuteZoneLabel = preview.Definition.Id == CleanupZoneId.RecycleBin ? "VIDER LA CORBEILLE" : "NETTOYER";
        IsValidationOpen = true;
        RequestVirgilState(VirgilCoreState.SensitiveAction, "VALIDATION");
        ValidationCoreState = VirgilCoreState.SensitiveAction;
        VirgilMessageRequested?.Invoke($"Validation requise.\nZone : {preview.Definition.DisplayName.ToLowerInvariant()}.\nAucune action ne sera effectuée sans confirmation.");
    }

    private void CompleteDecision(CleanupZoneDecision decision)
    {
        if (_activeDecision is null)
        {
            return;
        }

        ValidationCoreState = VirgilCoreState.Idle;
        IsValidationOpen = false;
        var activeDecision = _activeDecision;
        _activeDecision = null;
        activeDecision.TrySetResult(decision);
    }

    private void OnReviewSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CleanupReviewViewModel.HasSelection) || Review is null) return;
        var selected = Review.BuildSelection();
        var preview = CleanupSelectionAction.CreatePreview(selected);
        RequiresCriticalConfirmation = preview.RiskLevel == RiskLevel.Critical;
        CriticalConfirmationNotice = RequiresCriticalConfirmation ? CriticalNoticeFor(selected) : string.Empty;
        OnPropertyChanged(nameof(CanAcceptReview));
    }

    private void OnSelectionRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CleanupSelectionRow.IsSelected)) return;
        OnPropertyChanged(nameof(SelectionSummary));
        UpdateCommandState();
    }

    private void RebuildSelection(IReadOnlyList<CleanupGroupItem> groups)
    {
        foreach (var row in Groups.SelectMany(group => group.Rows))
            row.PropertyChanged -= OnSelectionRowChanged;
        Groups.Clear();
        foreach (var group in groups)
        {
            foreach (var row in group.Rows)
                row.PropertyChanged += OnSelectionRowChanged;
            Groups.Add(group);
        }

        Categories.Clear();
        foreach (var category in groups.SelectMany(group => group.Rows).GroupBy(row => CategoryLabel(row.Preview.Definition.Id))
            .Select(rows => new CleanupCategoryItem(rows.Key, rows)).OrderByDescending(category => category.Bytes))
            Categories.Add(category);

        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(SafetySummary));
    }

    private void PruneAfterExecution(IReadOnlyList<CleanupStepResult> results)
    {
        var items = results.SelectMany(step => step.Items).ToLookup(item => item.Path, StringComparer.OrdinalIgnoreCase);
        if (items.Count == 0) return;

        for (var index = _lastPreview.Count - 1; index >= 0; index--)
        {
            var preview = _lastPreview[index];
            if (!preview.Candidates.Any(candidate => items.Contains(candidate.FullPath))) continue;
            var candidates = preview.Candidates.Where(candidate =>
                    !items[candidate.FullPath].Any(item => item is { Result: CleanupItemResult.Deleted }))
                .Select(candidate => items[candidate.FullPath].LastOrDefault()?.Reason is { } reason
                    ? candidate with { ExclusionReason = reason }
                    : candidate).ToArray();
            var eligible = candidates.Where(candidate => candidate.IsEligible).ToArray();
            if (eligible.Length == 0)
                _lastPreview.RemoveAt(index);
            else
                _lastPreview[index] = preview with
                {
                    Candidates = candidates,
                    EligibleFileCount = eligible.Length,
                    EligibleBytes = eligible.Sum(candidate => candidate.SizeBytes)
                };
        }

        RebuildSelection(Enum.GetValues<CleanupGroup>().Select(group =>
            new CleanupGroupItem(group, _lastPreview.Where(preview => preview.Definition.Group == group))).ToArray());
    }

    private async Task RenderPreviewsAsync()
    {
        var entries = await Task.Run(BuildPreviewEntries);
        Entries = new ObservableCollection<object>(entries);
        AdditionalSections = BuildAdditionalSections(entries);
        OnPropertyChanged(nameof(Entries));
        OnPropertyChanged(nameof(AdditionalSections));
    }

    private static IReadOnlyList<CleanupInfoSection> BuildAdditionalSections(IReadOnlyList<object> entries)
    {
        var zones = entries.OfType<CleanupZoneItemViewModel>().ToArray();
        var safe = zones.Where(zone => zone.Preview.Definition.Classification == CleanupClassification.Cleanable).ToArray();
        var advanced = zones.Where(zone => zone.Preview.Definition.Classification is
            CleanupClassification.AdvancedCleanable or CleanupClassification.InformationOnly).ToArray();
        var cards = entries.OfType<CleanupTextCardItem>().ToArray();
        var review = entries.OfType<CleanupReviewItemViewModel>().ToArray();

        return
        [
            CreateZoneSection("Nettoyage sûr", safe),
            CreateZoneSection("Nettoyage avancé", advanced),
            new("Nettoyage technique bloqué", [cards[0]]),
            new($"À revoir manuellement — {review.Length} élément(s)", [cards[1], .. review]),
            new("Protégé", [cards[2]])
        ];
    }

    private static CleanupInfoSection CreateZoneSection(string title, CleanupZoneItemViewModel[] zones)
    {
        var bytes = zones.Select(zone => zone.Preview).Where(CleanupSelectionPolicy.CanSelect).Sum(preview => preview.EligibleBytes);
        return new($"{title} — {zones.Length} zone(s) · {FormatBytes(bytes)} sélectionnables", zones);
    }

    private IReadOnlyList<object> BuildPreviewEntries()
    {
        var entries = new List<object>();

        AddCategorySection(entries, "NETTOYAGE SÛR", CleanupClassification.Cleanable);
        AddCategorySection(entries, "NETTOYAGE AVANCÉ", CleanupClassification.AdvancedCleanable);

        entries.Add(new CleanupTextCardItem("NETTOYAGE TECHNIQUE BLOQUÉ\nLes accès refusés sont signalés. Toute réparation exige un chemin technique autorisé, une confirmation critique et le helper élevé. Aucune commande libre takeown."));

        entries.Add(new CleanupTextCardItem("À REVOIR MANUELLEMENT\nLes gros fichiers, dossiers, téléchargements, archives, ISO, vidéos, photos, projets et sauvegardes restent en lecture seule. Aucun bouton supprimer."));
        if (_lastStorageAnalysis is not null)
        {
            foreach (var item in _lastStorageAnalysis.Items.Take(20))
            {
                entries.Add(new CleanupReviewItemViewModel(item, _processRunner, message => VirgilMessageRequested?.Invoke(message)));
            }
        }

        entries.Add(new CleanupTextCardItem("PROTÉGÉ\nPhotos, vidéos, documents, projets, sauvegardes, jeux, applications, cloud, réseau, lecteurs externes et profils ambigus ne sont jamais nettoyés automatiquement."));

        if (entries.Count == 0)
        {
            entries.Add(new CleanupTextCardItem("Aucune zone analysée."));
        }
        return entries;
    }

    private void AddCategorySection(List<object> entries, string title, CleanupClassification classification)
    {
        entries.Add(new CleanupSectionTitleItem(title));
        foreach (var preview in _lastPreview
            .Where(preview => preview.Definition.Classification == classification)
            .OrderBy(preview => preview.Definition.DisplayOrder))
        {
            entries.Add(new CleanupZoneItemViewModel(preview));
        }

        foreach (var preview in _lastPreview
            .Where(preview => preview.Definition.Classification == CleanupClassification.InformationOnly)
            .Where(preview => classification == CleanupClassification.AdvancedCleanable)
            .OrderBy(preview => preview.Definition.DisplayOrder))
        {
            entries.Add(new CleanupZoneItemViewModel(preview));
        }
    }

    private void AnnouncePreviewResult()
    {
        var totalBytes = _lastEstimate?.PotentialBytes ?? 0;
        var reviewCount = _lastEstimate?.ReviewItemCount ?? 0;

        if (totalBytes == 0)
        {
            VirgilMessageRequested?.Invoke("Analyse terminée.\nAucun nettoyage nécessaire.");
            return;
        }

        VirgilMessageRequested?.Invoke($"Prévisualisation terminée.\n{_lastPreview.Count} zones analysées.\n{FormatBytes(totalBytes)} potentiellement récupérables.\n{reviewCount} éléments personnels ou ambigus à revoir, aucune suppression proposée.");
    }

    private void AnnounceSessionEnd(CleanupSessionReport report)
    {
        if (IsCancellationReport(report))
        {
            VirgilMessageRequested?.Invoke("Nettoyage interrompu.\nLes zones restantes n'ont pas été modifiées.");
            return;
        }

        if (HasBlockingFailure(report))
        {
            VirgilMessageRequested?.Invoke("Nettoyage interrompu.\nRapport partiel disponible.");
            return;
        }

        var failedRecycle = report.Results.FirstOrDefault(result => result.Zone.Id == CleanupZoneId.RecycleBin && result.Status == CleanupStepStatus.Failed);
        if (failedRecycle is not null)
        {
            VirgilMessageRequested?.Invoke($"Nettoyage terminé avec erreurs.\nCorbeille : {failedRecycle.Errors.FirstOrDefault() ?? "échec sans détail."}\nRapport disponible.");
            return;
        }

        if (NoDeletionMessage(report) is { } noDeletion)
        {
            VirgilMessageRequested?.Invoke(noDeletion);
            return;
        }

        var recycleSummary = report.Results.Any(result => result.Zone.Id == CleanupZoneId.RecycleBin && result.Status == CleanupStepStatus.Completed)
            ? $"\nCorbeille vidée et vérifiée : {FormatBytes(CleanupDeletionSummary.RecycleBytes(report))} libérés." : "";
        VirgilMessageRequested?.Invoke($"Nettoyage terminé.\n{string.Join("\n", report.Results.Where(r => r.Zone.Id != CleanupZoneId.RecycleBin && (r.DeletedFiles > 0 || SystemCleanupZones.Handles(r.Zone.Id))).Select(r => SystemCleanupZones.Handles(r.Zone.Id) ? r.SpaceSummary ?? "Espace libéré non mesuré : espace libre du disque système indisponible." : CleanupDeletionSummary.Zone(r)))}{recycleSummary}\nRapport disponible.");
    }

    private static string? NoDeletionMessage(CleanupSessionReport report)
    {
        var skipped = report.Results.Sum(step => step.SkippedFiles);
        return report.DeletedFiles == 0 && skipped + report.ErrorFiles > 0
            && report.Results.All(r => !SystemCleanupZones.Handles(r.Zone.Id) || r.DeletedBytes == 0)
            ? $"Nettoyage terminé : aucun fichier supprimé.\n{skipped} ignorés, {report.ErrorFiles} en échec : voir le rapport."
            : null;
    }

    private void AnnounceZoneResult(CleanupStepResult result)
    {
        if (result.Status == CleanupStepStatus.Expired)
        {
            VirgilMessageRequested?.Invoke($"Zone expirée : {result.Zone.DisplayName}.\nRelancez l'analyse.");
            return;
        }

        VirgilMessageRequested?.Invoke(result.Zone.Id == CleanupZoneId.RecycleBin
            ? $"Corbeille : {FormatBytes(result.DeletedBytes)} libérés."
            : SystemCleanupZones.Handles(result.Zone.Id)
                ? (result.SpaceSummary ?? "Espace libéré non mesuré : espace libre du disque système indisponible.") + $"\n{result.ErrorFiles} fichiers non traités."
                : $"{CleanupDeletionSummary.Zone(result)}.\n{result.ErrorFiles} fichiers non traités.");
    }

    private void CompleteSessionState(CleanupSessionReport report)
    {
        StatusText = $"Rapport prêt : {CleanupDeletionSummary.Totals(report)}, corbeille : {FormatBytes(CleanupDeletionSummary.RecycleBytes(report))} libérés.";

        if (IsCancellationReport(report))
        {
            RequestVirgilState(VirgilCoreState.Idle, "REPOS");
            return;
        }

        if (HasBlockingFailure(report))
        {
            RequestVirgilState(VirgilCoreState.Error, "ERREUR");
            return;
        }

        if (report.Errors.Count > 0 || report.ErrorFiles > 0)
        {
            RequestVirgilState(VirgilCoreState.Warning, "ATTENTION");
            return;
        }

        RequestVirgilState(VirgilCoreState.Success, "TERMINÉ");
    }

    private void ShowReport()
    {
        if (_lastReport is null)
        {
            VirgilMessageRequested?.Invoke("Aucun rapport nettoyage disponible.");
            return;
        }

        ReportText = FormatReport(_lastReport, _lastPreview.Count);
        IsReportOpen = true;
        ReportCoreState = IsCancellationReport(_lastReport) || _lastReport.Errors.Count > 0 || _lastReport.ErrorFiles > 0
            ? VirgilCoreState.Warning
            : VirgilCoreState.Success;
    }

    private void HideReport()
    {
        ReportCoreState = VirgilCoreState.Idle;
        IsReportOpen = false;
    }

    private static bool IsKeptRemnant(CleanupStepResult result) =>
        result.Zone.Id == CleanupZoneId.SoftwareLeftovers &&
        !result.Items.Any(item => item is { Result: CleanupItemResult.Deleted } && IsRemnantRoot(result.Zone, item.Path));

    private static bool IsRemnantRoot(CleanupZoneDefinition zone, string path) =>
        string.Equals(zone.RootPath, path, StringComparison.OrdinalIgnoreCase) ||
        zone.RemnantZones.Any(remnant => string.Equals(remnant.RootPath, path, StringComparison.OrdinalIgnoreCase));

    private static string KeptRemnantSummary(IEnumerable<CleanupStepResult> results)
    {
        var keptItems = results.SelectMany(result => result.Items
            .Where(item => item is not { Result: CleanupItemResult.Deleted })
            .Select(item => (Item: item, Directory: IsRemnantRoot(result.Zone, item.Path) ||
                item.Reason is "Dossier protégé ou hors racine validée." or "Dossier non vide." ||
                item.Reason?.StartsWith("Suppression du dossier impossible", StringComparison.Ordinal) == true)))
            .ToArray();
        var files = keptItems.Where(entry => !entry.Directory).ToArray();
        var reason = (files.Length > 0 ? files : keptItems)
            .GroupBy(entry => entry.Item.Reason ?? entry.Item.Code ?? "Motif indisponible.")
            .MaxBy(group => group.Count())?.Key ?? "Motif indisponible.";
        return $"Dossier du reste conservé : {files.Length} fichier(s) non supprimé(s) — {reason}";
    }

    private static string FormatReport(CleanupSessionReport report, int analyzedZones)
    {
        var ignoredFiles = report.Results.Sum(result => result.SkippedFiles);
        var partialErrors = report.Errors.Count + report.Results.Sum(result => result.Errors.Count);
        var builder = new StringBuilder();
        builder.AppendLine($"Date : {report.StartedAt:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"Durée : {report.Duration.TotalSeconds:0.0} s");
        builder.AppendLine($"Zones analysées : {analyzedZones}");
        builder.AppendLine($"Zones exécutées : {CountExecutedZones(report)}");
        builder.AppendLine($"Zones passées : {report.SkippedZones}");
        builder.AppendLine($"Annulation : {(IsCancellationReport(report) ? "oui" : "non")}");
        builder.AppendLine($"Fichiers supprimés définitivement : {CleanupDeletionSummary.FileCount(report)} ({FormatBytes(CleanupDeletionSummary.FileBytes(report))})");
        var uncounted = CleanupDeletionSummary.UncountedBytes(report);
        if (uncounted > 0)
            builder.AppendLine($"Nettoyage par les outils Windows : {FormatBytes(uncounted)} libérés (nombre de fichiers non communiqué)");
        foreach (var step in report.Results.Where(r => r.Zone.Id != CleanupZoneId.RecycleBin &&
            (r.DeletedFiles > 0 || SystemCleanupZones.Handles(r.Zone.Id))))
            builder.AppendLine(SystemCleanupZones.Handles(step.Zone.Id)
                ? step.SpaceSummary ?? "Espace libéré non mesuré : espace libre du disque système indisponible." : CleanupDeletionSummary.Zone(step));
        builder.AppendLine($"Fichiers supprimés de la corbeille : {CleanupDeletionSummary.RecycleCount(report)}");
        builder.AppendLine($"Volume libéré : {FormatBytes(report.DeletedBytes)}");
        builder.AppendLine($"Volume estimé : {FormatBytes(report.EstimatedBytes)}");
        builder.AppendLine($"Éléments à revoir : {report.ReviewItems} - {FormatBytes(report.ReviewBytes)}");
        builder.AppendLine($"Éléments protégés : {report.ProtectedItems}");
        builder.AppendLine($"Zones avancées refusées : {report.AdvancedRefused}");
        builder.AppendLine($"Points de réanalyse ignorés : {report.ReparsePointsIgnored}");
        builder.AppendLine($"Redémarrage conseillé : {(report.RestartRecommended ? "oui" : "non")}");
        builder.AppendLine("Aucun fichier personnel supprimé automatiquement.");
        builder.AppendLine($"Fichiers verrouillés : {report.ErrorFiles}");
        builder.AppendLine($"Fichiers ignorés : {ignoredFiles}");
        builder.AppendLine($"Erreurs partielles : {partialErrors}");
        builder.AppendLine();

        foreach (var result in report.Results)
        {
            var status = result.DeletedFiles == 0 && result.Items.Count > 0 &&
                result.Status is CleanupStepStatus.Completed or CleanupStepStatus.PartialFailure
                ? "terminée — aucun fichier supprimé" : StatusLabel(result.Status);
            builder.AppendLine($"{result.Zone.DisplayName} : {status}");
            if (IsKeptRemnant(result))
                builder.AppendLine("  " + KeptRemnantSummary([result]));
            builder.AppendLine(result.Zone.Id == CleanupZoneId.RecycleBin
                ? result.Status == CleanupStepStatus.Completed
                    ? $"  Corbeille vidée et vérifiée : {result.DeletedFiles} élément(s) - {FormatBytes(result.DeletedBytes)}"
                    : $"  Corbeille : {result.DeletedFiles} - {FormatBytes(result.DeletedBytes)}"
                : SystemCleanupZones.Handles(result.Zone.Id)
                    ? "  " + (result.SpaceSummary ?? "Espace libéré non mesuré : espace libre du disque système indisponible.")
                    : CleanupDeletionSummary.Zone(result));
            builder.AppendLine($"  Ignorés : {result.SkippedFiles} - Erreurs : {result.ErrorFiles}");

            foreach (var error in result.Errors.Take(3))
            {
                builder.AppendLine($"  Erreur : {error}");
            }
        }

        var items = report.Results.SelectMany(result => result.Items).ToArray();
        var reasons = items.Where(item => item is not { Result: CleanupItemResult.Deleted })
            .GroupBy(item => item.Reason ?? item.Code ?? "Motif indisponible.");
        if (reasons.Any())
        {
            builder.AppendLine();
            builder.AppendLine("Motifs des fichiers ignorés ou en échec");
            foreach (var reason in reasons)
            {
                builder.AppendLine($"{reason.Key} ({reason.Count()})");
                foreach (var example in reason.Take(3)) builder.AppendLine($"  {example.Path}");
            }
        }

        if (items.Length > 0)
        {
            builder.AppendLine();
            builder.AppendLine("Journal par élément");
            foreach (var item in items.Take(200))
            {
                var outcome = item switch
                {
                    { Result: CleanupItemResult.Deleted } => "supprimé",
                    { Result: CleanupItemResult.Skipped } => $"ignoré : {item.Reason}",
                    _ => $"échec : {item.Code}"
                };
                builder.AppendLine($"{item.Path} — {outcome}");
            }
            if (items.Length > 200) builder.AppendLine($"… {items.Length - 200} autres éléments");
        }

        if (report.Errors.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("Erreurs session :");

            foreach (var error in report.Errors.Take(5))
            {
                builder.AppendLine($"- {error}");
            }
        }

        return builder.ToString();
    }

    private void RequestVirgilState(VirgilCoreState state, string label)
    {
        MiniCoreState = state;
        VirgilStateRequested?.Invoke(state, label);
    }

    private static int CountExecutedZones(CleanupSessionReport report)
    {
        return report.Results.Count(result => result.Status is
            CleanupStepStatus.Completed or
            CleanupStepStatus.PartialFailure or
            CleanupStepStatus.Expired or
            CleanupStepStatus.Failed);
    }


    private static bool IsCancellationReport(CleanupSessionReport report)
    {
        return report.CancelledZones > 0 ||
            report.Errors.Any(error => error.Contains("annulée", StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasBlockingFailure(CleanupSessionReport report)
    {
        return report.Results.Count == 0 &&
            report.Errors.Any(error => error.Contains("Erreur", StringComparison.OrdinalIgnoreCase));
    }

    private static string StatusLabel(CleanupStepStatus status)
    {
        return status switch
        {
            CleanupStepStatus.Completed => "terminée",
            CleanupStepStatus.Skipped => "passée",
            CleanupStepStatus.Cancelled => "annulée",
            CleanupStepStatus.Expired => FrenchDisplayLabels.PreviewExpired,
            CleanupStepStatus.PartialFailure => "partielle",
            _ => "échec"
        };
    }

    internal static string LogicalRootLabel(CleanupZoneId zoneId)
    {
        return zoneId switch
        {
            CleanupZoneId.UserTemporaryFiles => "%TEMP% utilisateur",
            CleanupZoneId.UserCrashDumps => "%LOCALAPPDATA%\\CrashDumps",
            CleanupZoneId.DirectXShaderCache => "%LOCALAPPDATA%\\D3DSCache",
            _ => "Zone autorisée"
        };
    }

    private static string CategoryLabel(CleanupZoneId id) => id switch
    {
        CleanupZoneId.SoftwareLeftovers => "Restes de logiciels désinstallés",
        CleanupZoneId.RecycleBin => "Corbeille",
        CleanupZoneId.WindowsUpdateCache or CleanupZoneId.DeliveryOptimizationCache or CleanupZoneId.WindowsComponentStore => "Nettoyage de Windows",
        CleanupZoneId.WindowsOld or CleanupZoneId.PrefetchInformation or CleanupZoneId.OldDownloads => "Informations et à vérifier",
        _ => "Temporaires et caches"
    };

    private bool HasSelection() => Groups.SelectMany(g => g.Rows).Any(r => r.CanSelect && r.IsSelected);

    private bool HasExecutable(CleanupClassification classification)
    {
        return _lastPreview.Any(preview => preview.Definition.Classification == classification && preview.Definition.IsExecutable && preview.HasEligibleCandidates);
    }

    internal static string ClassificationLabel(CleanupClassification classification)
    {
        return classification switch
        {
            CleanupClassification.Cleanable => "nettoyable sûr",
            CleanupClassification.AdvancedCleanable => "nettoyable avancé",
            CleanupClassification.ReviewOnly => "à revoir manuellement",
            CleanupClassification.Protected => "protégé",
            _ => "information seulement"
        };
    }

    internal static string RiskLabel(CleanupRiskLevel risk)
    {
        return risk switch
        {
            CleanupRiskLevel.Low => "faible",
            CleanupRiskLevel.Medium => "moyen",
            _ => "élevé"
        };
    }

    internal static string FormatAge(TimeSpan age)
    {
        return age.TotalDays >= 1 ? $"{age.TotalDays:0} jours" : $"{age.TotalHours:0} heures";
    }

    internal static string FormatBytes(long bytes)
    {
        return ScanRules.FormatBytes(bytes);
    }

    private enum CleanupZoneDecision
    {
        Execute,
        Skip,
        CancelAll
    }
}

