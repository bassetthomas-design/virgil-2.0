using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Virgil.Core.LocalAi;
using static Virgil.Core.LocalAi.LocalAiCoordinatorMessages;

namespace Virgil.App.ViewModels;

public sealed partial class LocalAiViewModel : ObservableObject
{
    private readonly ILocalAiCoordinator _coordinator;
    private CancellationTokenSource? _downloadCancellation;
    private CancellationTokenSource? _questionCancellation;
    private bool _changingSettings;
    private bool _shuttingDown;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanTalkToVirgil))]
    [NotifyCanExecuteChangedFor(nameof(SendQuestionCommand))]
    private bool isEnabled;
    [ObservableProperty] private string modelFolder = string.Empty;
    [ObservableProperty] private string precheckMessage = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRamWarning))]
    private string? ramWarning;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool canActivate;
    [ObservableProperty] private bool isRuntimeInstalled;
    [ObservableProperty] private bool isModelInstalled;
    [ObservableProperty] private bool isServerRunning;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool hasDownloadConsent;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelDownloadCommand))]
    private bool isDownloading;
    [ObservableProperty] private int downloadPercent;
    [ObservableProperty] private string downloadStatus = string.Empty;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelQuestionCommand))]
    private bool isAsking;
    [ObservableProperty] private string questionText = string.Empty;
    [ObservableProperty] private string statusMessage = string.Empty;

    public bool CanTalkToVirgil => IsEnabled;
    public bool HasRamWarning => !string.IsNullOrEmpty(RamWarning);
    public int MaxQuestionLength => LocalAiCoordinatorMessages.MaxQuestionLength;
    public ObservableCollection<LocalAiChatTurn> Messages { get; } = [];

    public LocalAiViewModel(ILocalAiCoordinator coordinator)
    {
        _coordinator = coordinator;
        ApplySnapshot(coordinator.GetSnapshot());
    }

    private bool CanChangeSettings() => !_changingSettings && !_shuttingDown && !IsDownloading;
    private bool CanInstall() => CanChangeSettings() && !IsAsking && CanActivate && HasDownloadConsent;
    private bool CanSendQuestion() => CanChangeSettings() && !IsAsking && IsEnabled;
    private bool CanCancelDownload() => IsDownloading;
    private bool CanCancelQuestion() => IsAsking;

    [RelayCommand(CanExecute = nameof(CanChangeSettings))]
    private void RefreshPrecheck() => ApplySnapshot(_coordinator.GetSnapshot());

    [RelayCommand(CanExecute = nameof(CanChangeSettings))]
    private Task SetEnabled(bool enabled) =>
        ChangeSettingsAsync(() => _coordinator.SetEnabledAsync(enabled, default));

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
        var progress = new Progress<LocalAiDownloadProgress>(update =>
        {
            if (!ReferenceEquals(_downloadCancellation, cancellation) || cancellation.IsCancellationRequested)
                return;

            if (downloadingRuntime && update.Phase == LocalAiDownloadPhase.Completed)
            {
                downloadingRuntime = false;
                DownloadStatus = DownloadingModel;
                DownloadPercent = 0;
                return;
            }

            DownloadPercent = update.Percent;
        });
        try
        {
            var download = await _coordinator.InstallAsync(true, progress, cancellation.Token);
            if (download.Succeeded)
                DownloadPercent = 100;
            DownloadStatus = download.Failure == LocalAiDownloadFailure.Cancelled
                ? DownloadCancelled : download.Message;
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

    [RelayCommand(CanExecute = nameof(CanSendQuestion))]
    private async Task SendQuestion()
    {
        if (!CanChangeSettings() || IsAsking)
            return;

        var question = QuestionText?.Trim() ?? string.Empty;
        if (!IsEnabled || question.Length == 0 || question.Length > MaxQuestionLength)
        {
            StatusMessage = !IsEnabled ? ModuleDisabled
                : question.Length == 0 ? LocalAiAssistantService.EmptyQuestionMessage : QuestionTooLong;
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _questionCancellation = cancellation;
        IsAsking = true;
        NotifyWorkflowCommands();
        StatusMessage = IsServerRunning ? string.Empty : StartingServer;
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
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelQuestion))]
    private void CancelQuestion() => _questionCancellation?.Cancel();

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
        PrecheckMessage = snapshot.Precheck.Message;
        RamWarning = snapshot.Precheck.RamWarning;
        CanActivate = snapshot.Precheck.CanActivate;
        IsRuntimeInstalled = snapshot.IsRuntimeInstalled;
        IsModelInstalled = snapshot.IsModelInstalled;
        IsServerRunning = snapshot.IsServerRunning;
    }

    private void NotifyWorkflowCommands()
    {
        RefreshPrecheckCommand.NotifyCanExecuteChanged();
        SetEnabledCommand.NotifyCanExecuteChanged();
        UpdateModelFolderCommand.NotifyCanExecuteChanged();
        InstallCommand.NotifyCanExecuteChanged();
        SendQuestionCommand.NotifyCanExecuteChanged();
    }
}
