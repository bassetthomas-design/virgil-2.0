using System.Diagnostics;
using System.Globalization;
using Virgil.Core.Processes;
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Virgil.Core.LocalAi;
using static Virgil.Core.LocalAi.LocalAiCoordinatorMessages;

namespace Virgil.App.ViewModels;

public sealed partial class LocalAiViewModel : ObservableObject
{
    private const string Thinking = "Virgil réfléchit…";
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private readonly IProcessRunner? _processRunner;
    private readonly ILocalAiCoordinator _coordinator;
    private CancellationTokenSource? _downloadCancellation;
    private CancellationTokenSource? _questionCancellation;
    private bool _changingSettings;
    private bool _stoppingEngine;
    private bool _shuttingDown;
    private bool _uninstalling;
    private int _reportRefreshVersion;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanTalkToVirgil), nameof(ActivationHelp))]
    [NotifyCanExecuteChangedFor(nameof(SendQuestionCommand))]
    private bool isEnabled;
    [ObservableProperty] private string modelFolder = string.Empty;
    [ObservableProperty] private string precheckMessage = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRamWarning))]
    private string? ramWarning;
    [NotifyPropertyChangedFor(nameof(CanEnableModule))]
    [NotifyCanExecuteChangedFor(nameof(SetEnabledCommand))]
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool canActivate;
    [NotifyPropertyChangedFor(nameof(CanEnableModule), nameof(CanTalkToVirgil), nameof(ActivationHelp), nameof(CanOpenFolder))]
    [NotifyCanExecuteChangedFor(nameof(SetEnabledCommand), nameof(OpenFolderCommand))]
    [ObservableProperty] private bool isRuntimeInstalled;
    [NotifyPropertyChangedFor(nameof(CanEnableModule), nameof(CanTalkToVirgil), nameof(ActivationHelp), nameof(CanOpenFolder))]
    [NotifyCanExecuteChangedFor(nameof(SetEnabledCommand), nameof(OpenFolderCommand))]
    [ObservableProperty] private bool isModelInstalled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(EngineStateText))]
    [NotifyCanExecuteChangedFor(nameof(StopEngineCommand))]
    private bool isServerRunning;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool hasDownloadConsent;
    [NotifyPropertyChangedFor(nameof(CanEnableModule), nameof(CanOpenFolder))]
    [NotifyCanExecuteChangedFor(nameof(SetEnabledCommand), nameof(OpenFolderCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewConversationCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopEngineCommand))]
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelDownloadCommand))]
    private bool isDownloading;
    [ObservableProperty] private int downloadPercent;
    [ObservableProperty] private string downloadStatus = string.Empty;
    [NotifyPropertyChangedFor(nameof(CanEnableModule))]
    [NotifyCanExecuteChangedFor(nameof(SetEnabledCommand))]
    [NotifyCanExecuteChangedFor(nameof(NewConversationCommand), nameof(CopyLastReplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(StopEngineCommand))]
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelQuestionCommand))]
    private bool isAsking;
    [ObservableProperty] private string questionText = string.Empty;
    [ObservableProperty] private string statusMessage = string.Empty;
    [ObservableProperty] private string reportAvailabilityText = string.Empty;
    [ObservableProperty] private bool showHomeShortcut;

    [ObservableProperty] private string driveSummary = string.Empty;
    [ObservableProperty] private bool isDefaultSystemFolder;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RequestUninstallCommand), nameof(ConfirmUninstallCommand), nameof(CancelUninstallCommand))]
    private bool isUninstallConfirmationVisible;

    public bool CanTalkToVirgil => IsEnabled && IsRuntimeInstalled && IsModelInstalled;
    public bool IsUninstalling => _uninstalling;
    public string EngineStateText => IsServerRunning ? EngineRunning : EngineSleeping;
    public bool CanEnableModule => CanChangeSettings() && !IsAsking && CanActivate && IsRuntimeInstalled && IsModelInstalled;
    public bool CanOpenFolder => !_uninstalling && !IsDownloading && (IsRuntimeInstalled || IsModelInstalled);
    public string DefaultFolderWarning =>
        "Dossier par défaut sur le disque de l’ordinateur. Pour ne pas occuper 5,2 Go sur votre disque principal, cliquez sur « Parcourir… » et choisissez une clé USB (format NTFS ou exFAT).";
    public string ActivationHelp => !IsRuntimeInstalled || !IsModelInstalled
        ? "Disponible une fois le moteur et le modèle téléchargés et vérifiés à l’étape 3."
        : IsEnabled ? "Module prêt : vous pouvez maintenant cliquer sur « Parler à Virgil » dans le menu." : string.Empty;
    public bool HasRamWarning => !string.IsNullOrEmpty(RamWarning);
    public int MaxQuestionLength => LocalAiCoordinatorMessages.MaxQuestionLength;
    public ObservableCollection<LocalAiChatTurn> Messages { get; } = [];
    public Action<string>? CopyToClipboard { get; set; }
    public Action<Action>? DispatchToUi { get; set; }
    public SynchronizationContext? UiContext { get; set; }

    public LocalAiViewModel(ILocalAiCoordinator coordinator, IProcessRunner? processRunner = null)
    {
        _coordinator = coordinator;
        _processRunner = processRunner;
        UiContext = SynchronizationContext.Current;
        _coordinator.ServerStateChanged += OnServerStateChanged;
        Messages.CollectionChanged += (_, _) =>
        {
            NewConversationCommand.NotifyCanExecuteChanged();
            CopyLastReplyCommand.NotifyCanExecuteChanged();
        };
        ApplySnapshot(coordinator.GetSnapshot());
    }

    private void OnServerStateChanged(object? sender, EventArgs args)
    {
        void RefreshState() => IsServerRunning = _coordinator.IsServerRunning;

        if (DispatchToUi is { } dispatch)
            dispatch(RefreshState);
        else if (UiContext is { } context && !ReferenceEquals(SynchronizationContext.Current, context))
            context.Post(_ => RefreshState(), null);
        else
            RefreshState();
    }

    private bool CanChangeSettings() => !_changingSettings && !_stoppingEngine && !_shuttingDown && !IsDownloading && !_uninstalling;
    private bool CanInstall() => CanChangeSettings() && !IsAsking && CanActivate && HasDownloadConsent;
    private bool CanSendQuestion() => CanChangeSettings() && !IsAsking && CanTalkToVirgil;
    private bool CanCancelDownload() => IsDownloading;
    private bool CanCancelQuestion() => IsAsking;
    private bool CanStopEngine() => CanChangeSettings() && !IsAsking && IsServerRunning;

    private bool CanStartNewConversation() => CanChangeSettings() && !IsAsking && Messages.Count > 0;
    private bool CanCopyLastReply() => !IsAsking && Messages.Any(message => !message.IsUser);

    [RelayCommand(CanExecute = nameof(CanStartNewConversation))]
    private void NewConversation()
    {
        if (!CanStartNewConversation())
            return;

        _coordinator.ClearConversation();
        Messages.Clear();
        StatusMessage = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanCopyLastReply))]
    private void CopyLastReply()
    {
        if (IsAsking || Messages.LastOrDefault(message => !message.IsUser) is not { } reply)
            return;

        try
        {
            if (CopyToClipboard is { } copy)
                copy(reply.Text);
            else
                System.Windows.Clipboard.SetText(reply.Text);
            StatusMessage = "Réponse copiée.";
        }
        catch (Exception)
        {
            StatusMessage = "Impossible de copier la réponse.";
        }
    }

    public async Task RefreshReportAvailabilityAsync()
    {
        var version = ++_reportRefreshVersion;
        LocalAiReportAvailability availability;
        try
        {
            availability = await _coordinator.GetReportAvailabilityAsync(default);
        }
        catch (Exception)
        {
            availability = new(0, true);
        }

        if (version != _reportRefreshVersion)
            return;

        ReportAvailabilityText = availability switch
        {
            { HistoryUnreadable: true } => "Historique des rapports illisible",
            { ReportCount: 0 } => "Aucun rapport enregistré",
            { ReportCount: 1 } => "1 rapport disponible",
            _ => string.Create(French, $"{availability.ReportCount} rapports disponibles")
        };
        ShowHomeShortcut = availability is { HistoryUnreadable: false, ReportCount: 0 };
    }

    [RelayCommand(CanExecute = nameof(CanChangeSettings))]
    private void RefreshPrecheck()
    {
        ApplySnapshot(_coordinator.GetSnapshot());
        NotifyWorkflowCommands();
    }

    private bool CanSetEnabled(bool enabled) => enabled ? CanEnableModule : CanChangeSettings() && !IsAsking;

    [RelayCommand(CanExecute = nameof(CanSetEnabled))]
    private async Task SetEnabled(bool enabled)
    {
        if (!CanSetEnabled(enabled))
        {
            if (enabled && (!IsRuntimeInstalled || !IsModelInstalled))
                DownloadStatus = InstallRequiredBeforeEnable;
            return;
        }
        await ChangeSettingsAsync(() => _coordinator.SetEnabledAsync(enabled, default));
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private async Task OpenFolder()
    {
        if (IsDownloading || _uninstalling) return;
        if (!Directory.Exists(ModelFolder))
        {
            StatusMessage = DownloadStatus = OpenFolderUnavailable;
            return;
        }

        if (_processRunner is null || !(await _processRunner.LaunchAsync(
            new ProcessLaunchRequest("explorer.exe", [ModelFolder], UseShellExecute: true), default)).Started)
            StatusMessage = DownloadStatus = OpenFolderFailed;
    }

    [RelayCommand(CanExecute = nameof(CanChangeSettings))]
    private Task UpdateModelFolder(string? folder) =>
        ChangeSettingsAsync(() => _coordinator.SetModelFolderAsync(folder, default));

    private async Task ChangeSettingsAsync(Func<Task<LocalAiStateSnapshot>> change)
    {
        if (!CanChangeSettings())
            return;

        _changingSettings = true;
        NotifyWorkflowCommands();
        try
        {
            var snapshot = await change();
            ApplySnapshot(snapshot);
            StatusMessage = snapshot.Precheck.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ApplySnapshot(_coordinator.GetSnapshot());
            StatusMessage = LocalAiDownloadMessages.FileSystemError;
        }
        finally
        {
            _changingSettings = false;
            NotifyWorkflowCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task Install()
    {
        if (!HasDownloadConsent)
        {
            DownloadStatus = ConsentRequired;
            return;
        }

        if (!CanInstall())
            return;

        using var cancellation = new CancellationTokenSource();
        _downloadCancellation = cancellation;
        IsDownloading = true;
        HasDownloadConsent = false;
        DownloadPercent = 0;
        DownloadStatus = DownloadingRuntime;
        NotifyWorkflowCommands();

        var downloadingRuntime = true;
        var clock = new Stopwatch();
        long baseline = 0, previous = 0;
        var progress = new Progress<LocalAiDownloadProgress>(update =>
        {
            if (!ReferenceEquals(_downloadCancellation, cancellation) || cancellation.IsCancellationRequested)
                return;

            if (downloadingRuntime && update.Phase == LocalAiDownloadPhase.Completed)
            {
                downloadingRuntime = false;
                clock.Reset();
                DownloadStatus = DownloadingModel;
                DownloadPercent = 0;
                return;
            }

            DownloadPercent = update.Percent;
            if (update.Phase == LocalAiDownloadPhase.Verifying)
                DownloadStatus = VerifyingArtifact;
            else if (update.Phase == LocalAiDownloadPhase.Extracting)
                DownloadStatus = "Extraction du moteur local en cours…";
            else if (update.Phase == LocalAiDownloadPhase.Downloading)
            {
                if (!clock.IsRunning || update.ReceivedBytes < previous)
                {
                    baseline = update.ReceivedBytes;
                    clock.Restart();
                }
                previous = update.ReceivedBytes;
                var seconds = clock.Elapsed.TotalSeconds;
                var rate = seconds > 0 ? (previous - baseline) / seconds : 0;
                var remaining = rate > 0 ? (update.TotalBytes - previous) / rate : double.PositiveInfinity;
                var eta = rate <= 0 ? "calcul du temps restant…" : remaining < 60
                    ? "moins d’une minute restante" : $"environ {Math.Ceiling(remaining / 60)} min restantes";
                var label = downloadingRuntime ? DownloadingRuntime : DownloadingModel;
                const double mo = 1_000_000;
                DownloadStatus = string.Create(French,
                    $"{label} {previous / mo:0.0} / {update.TotalBytes / mo:0.0} Mo ({update.Percent} %) — {rate / mo:0.0} Mo/s — {eta}");
            }
        });
        try
        {
            var download = await _coordinator.InstallAsync(true, progress, cancellation.Token);
            if (download.Succeeded)
                DownloadPercent = 100;
            DownloadStatus = download.Message;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            DownloadStatus = DownloadCancelled;
        }
        finally
        {
            _downloadCancellation = null;
            IsDownloading = false;
            ApplySnapshot(_coordinator.GetSnapshot());
            NotifyWorkflowCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelDownload))]
    private void CancelDownload() => _downloadCancellation?.Cancel();

    private bool CanRequestUninstall() => CanChangeSettings() && !IsAsking && !IsUninstallConfirmationVisible
        && (IsRuntimeInstalled || IsModelInstalled || IsEnabled || Directory.Exists(ModelFolder));

    private bool CanConfirmUninstall() => IsUninstallConfirmationVisible && CanChangeSettings() && !IsAsking;

    [RelayCommand(CanExecute = nameof(CanRequestUninstall))]
    private void RequestUninstall()
    {
        if (CanRequestUninstall())
            IsUninstallConfirmationVisible = true;
    }

    [RelayCommand(CanExecute = nameof(CanConfirmUninstall))]
    private void CancelUninstall()
    {
        if (!CanConfirmUninstall())
            return;
        IsUninstallConfirmationVisible = false;
        DownloadStatus = "Suppression annulée. Rien n’a été supprimé.";
    }

    [RelayCommand(CanExecute = nameof(CanConfirmUninstall))]
    private async Task ConfirmUninstall()
    {
        if (!CanConfirmUninstall())
            return;

        _uninstalling = true;
        IsUninstallConfirmationVisible = false;
        DownloadStatus = "Suppression du module IA en cours…";
        NotifyWorkflowCommands();
        try
        {
            var result = await _coordinator.UninstallAsync(default);
            ApplySnapshot(result.Snapshot);
            Messages.Clear();
            StatusMessage = string.Empty;
            DownloadStatus = result.Message;
        }
        catch (Exception)
        {
            DownloadStatus = UninstallFailed;
            try { ApplySnapshot(_coordinator.GetSnapshot()); }
            catch (Exception) { }
        }
        finally
        {
            _uninstalling = false;
            NotifyWorkflowCommands();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSendQuestion))]
    private async Task SendQuestion()
    {
        if (!CanChangeSettings() || IsAsking)
            return;

        var question = QuestionText?.Trim() ?? string.Empty;
        if (!CanTalkToVirgil || question.Length == 0 || question.Length > MaxQuestionLength)
        {
            StatusMessage = !IsEnabled ? ModuleDisabled : !CanTalkToVirgil ? InstallRequiredBeforeEnable
                : question.Length == 0 ? LocalAiAssistantService.EmptyQuestionMessage : QuestionTooLong;
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _questionCancellation = cancellation;
        IsAsking = true;
        NotifyWorkflowCommands();
        IsServerRunning = _coordinator.IsServerRunning;
        StatusMessage = IsServerRunning ? Thinking : StartingServer;
        Messages.Add(new(true, question, DateTimeOffset.UtcNow));
        QuestionText = string.Empty;
        try
        {
            var reply = await _coordinator.AskAsync(question, cancellation.Token);
            AddReply(reply.Text, reply.Succeeded);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            AddReply(LocalAiServerMessages.Cancelled, succeeded: false);
        }
        finally
        {
            _questionCancellation = null;
            IsAsking = false;
            ApplySnapshot(_coordinator.GetSnapshot());
            NotifyWorkflowCommands();
            await RefreshReportAvailabilityAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelQuestion))]
    private void CancelQuestion() => _questionCancellation?.Cancel();

    [RelayCommand(CanExecute = nameof(CanStopEngine))]
    private async Task StopEngine()
    {
        if (!CanStopEngine())
            return;

        _stoppingEngine = true;
        NotifyWorkflowCommands();
        var stopped = false;
        try
        {
            await _coordinator.StopServerAsync(default);
            stopped = true;
        }
        catch (Exception)
        {
            // The engine state is refreshed even if stopping fails.
        }
        finally
        {
            IsServerRunning = _coordinator.IsServerRunning;
            if (stopped)
                StatusMessage = EngineStoppedManually;
            _stoppingEngine = false;
            NotifyWorkflowCommands();
        }
    }

    [RelayCommand]
    private async Task Shutdown()
    {
        if (_shuttingDown)
            return;

        _shuttingDown = true;
        NotifyWorkflowCommands();
        try
        {
            CancelDownload();
            CancelQuestion();
            await _coordinator.StopServerAsync(default);
            StatusMessage = ServerStopped;
        }
        finally
        {
            _shuttingDown = false;
            ApplySnapshot(_coordinator.GetSnapshot());
            NotifyWorkflowCommands();
        }
    }

    private void AddReply(string text, bool succeeded)
    {
        Messages.Add(new(false, text, DateTimeOffset.UtcNow));
        if (!_shuttingDown)
            StatusMessage = succeeded ? string.Empty : text;
    }

    private void ApplySnapshot(LocalAiStateSnapshot snapshot)
    {
        IsEnabled = snapshot.Enabled;
        ModelFolder = snapshot.ModelFolder;
        IsDefaultSystemFolder = snapshot.IsDefaultFolder && !snapshot.IsRemovableDrive;
        var driveType = snapshot.IsRemovableDrive ? "Clé USB / lecteur amovible" : "Disque de l’ordinateur";
        var free = snapshot.FreeBytes is long bytes ? (bytes / 1073741824d).ToString("0.0", French) : "—";
        DriveSummary = string.IsNullOrWhiteSpace(snapshot.DriveRoot) ? "Lecteur inconnu"
            : $"Lecteur {snapshot.DriveRoot} — {driveType} — Format : {snapshot.FileSystem ?? "—"} — Espace libre : {free} Gio";
        PrecheckMessage = snapshot.Precheck.Message;
        RamWarning = snapshot.Precheck.RamWarning;
        CanActivate = snapshot.Precheck.CanActivate;
        IsRuntimeInstalled = snapshot.IsRuntimeInstalled;
        IsModelInstalled = snapshot.IsModelInstalled;
        IsServerRunning = _coordinator.IsServerRunning;
    }

    private void NotifyWorkflowCommands()
    {
        if (!CanChangeSettings() || IsAsking)
            IsUninstallConfirmationVisible = false;
        OnPropertyChanged(nameof(IsUninstalling));
        OnPropertyChanged(nameof(CanOpenFolder));
        OnPropertyChanged(nameof(CanEnableModule));
        RefreshPrecheckCommand.NotifyCanExecuteChanged();
        SetEnabledCommand.NotifyCanExecuteChanged();
        UpdateModelFolderCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        SendQuestionCommand.NotifyCanExecuteChanged();
        NewConversationCommand.NotifyCanExecuteChanged();
        StopEngineCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        RequestUninstallCommand.NotifyCanExecuteChanged();
        ConfirmUninstallCommand.NotifyCanExecuteChanged();
        CancelUninstallCommand.NotifyCanExecuteChanged();
    }
}
