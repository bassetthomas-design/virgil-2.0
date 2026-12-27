using Virgil.App.Speech;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using Virgil.Core.Operations;

namespace Virgil.App.ViewModels;

public enum OperationFinalState { Neutral, Succeeded, NeedsReview, Failed, Cancelled }

/// <summary>État commun ; le propriétaire conserve le jeton et attend la fin des étapes sûres.</summary>
public sealed partial class LongOperationViewModel : ObservableObject
{
    private readonly Action _cancel;
    private readonly TimeProvider _clock;
    private readonly VirgilLinePicker _lines;
    private ITimer? _timer;
    private ThrottledOperationProgress? _progress;
    private SynchronizationContext? _context;
    private long _started;
    private long _generation;
    private bool _immediate;
    public LongOperationViewModel(Action cancel, TimeProvider? clock = null)
    { _cancel = cancel; _clock = clock ?? TimeProvider.System; _lines = new VirgilLinePicker(_clock); }
    [ObservableProperty] private bool isRunning;
    [ObservableProperty] private bool isVisible;
    [ObservableProperty] private bool isCancelling;
    [ObservableProperty] private bool isNonInterruptible;
    [ObservableProperty] private string step = string.Empty;
    [ObservableProperty] private double percent;
    [ObservableProperty] private bool isIndeterminate = true;
    [ObservableProperty] private string timing = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayedFinalSummary), nameof(HasDistinctCommentary))]
    private string finalSummary = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DisplayedFinalSummary), nameof(HasDistinctCommentary))]
    private string? shortFinalSummary;
    [ObservableProperty] private bool showStepDetails = true;
    public string DisplayedFinalSummary => ShortFinalSummary ?? FinalSummary;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDistinctCommentary))] private string commentary = string.Empty;
    [ObservableProperty] private OperationFinalState finalState = OperationFinalState.Neutral;
    [ObservableProperty] private string remark = string.Empty;
    public bool HumourAllowed { get; set; } = true;
    public bool HasDistinctCommentary => !string.IsNullOrWhiteSpace(Commentary)
        && !DisplayedFinalSummary.Contains(Commentary, StringComparison.Ordinal);
    public ObservableCollection<OperationStepViewModel> Steps { get; } = new();

    public void SetStep(string key, string title, string status, string detail = "")
    {
        if (!IsRunning) return;
        var item = Steps.FirstOrDefault(item => item.Key == key);
        if (item is null) { item = new OperationStepViewModel(key, title); Steps.Add(item); }
        item.Title = title;
        item.Status = status;
        item.Detail = detail;
    }

    // Fermeture explicite du bilan ; Start réinitialise aussi la présentation.
    [RelayCommand]
    private void Dismiss() { if (!IsRunning) IsVisible = false; }
    public bool CanCancel => IsRunning && !IsCancelling;
    partial void OnIsRunningChanged(bool value) { OnPropertyChanged(nameof(CanCancel)); CancelCommand.NotifyCanExecuteChanged(); }
    partial void OnIsCancellingChanged(bool value) { OnPropertyChanged(nameof(CanCancel)); CancelCommand.NotifyCanExecuteChanged(); }
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        AcknowledgeCancellation();
        _cancel();
    }
    public void AcknowledgeCancellation()
    {
        if (!IsRunning || IsCancelling) return;
        IsCancelling = true;
        IsVisible = true;
        Step = IsNonInterruptible
            ? "Annulation demandée — l’étape en cours se termine, rien d’autre ne sera lancé"
            : "Annulation en cours…";
    }
    public void Start(string label, bool immediately = false, bool nonInterruptible = false)
    {
        _timer?.Dispose(); _progress?.Dispose();
        var generation = ++_generation;
        _context = SynchronizationContext.Current;
        _started = _clock.GetTimestamp(); _immediate = immediately;
        FinalState = OperationFinalState.Neutral;
        Remark = _lines.PickRunning(HumourAllowed);
        ShowStepDetails = true; ShortFinalSummary = null;
        Steps.Clear(); FinalSummary = string.Empty; Commentary = string.Empty;
        IsCancelling = false; IsNonInterruptible = nonInterruptible;
        Step = label; Percent = 0; IsIndeterminate = true; IsRunning = true; IsVisible = immediately;
        _progress = new ThrottledOperationProgress(new CallbackProgress(value => Dispatch(() =>
        {
            if (generation != _generation || !IsRunning || IsCancelling) return;
            Step = string.IsNullOrWhiteSpace(value.Message) ? value.Step : value.Message;
            var percent = value.Percent ?? (value.Count > 0 ? 100d * value.Index / value.Count : (double?)null);
            IsIndeterminate = !percent.HasValue; Percent = Math.Clamp(percent ?? 0, 0, 100);
            UpdateTiming();
        })), _clock);
        UpdateTiming();
        _timer = _clock.CreateTimer(_ => Dispatch(() =>
        { if (generation == _generation && IsRunning) UpdateTiming(); }), null,
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
    }
    public void Report(OperationProgress progress) => _progress?.Report(progress);
    public void Complete(string result, bool wasCancelled = false, OperationFinalState finalState = OperationFinalState.Neutral)
    {
        _timer?.Dispose(); _timer = null; _progress?.Dispose(); _progress = null;
        var cancelled = IsCancelling || wasCancelled || finalState == OperationFinalState.Cancelled;
        FinalState = cancelled ? OperationFinalState.Cancelled : finalState;
        Remark = _lines.PickFinal(FinalState, HumourAllowed);
        if (!cancelled) { Percent = 100; IsIndeterminate = false; }
        foreach (var item in Steps.Where(item => item.Status == "En cours"))
        {
            item.Status = cancelled ? "Annulée" : "Non lancée";
            if (!cancelled) item.Detail = "Aucun résultat confirmé.";
        }
        IsRunning = false; IsVisible = true; Step = result; FinalSummary = result; UpdateTiming();
    }
    private void Dispatch(Action action)
    { if (_context is null || SynchronizationContext.Current == _context) action(); else _context.Post(_ => action(), null); }
    private void UpdateTiming()
    {
        var elapsed = _clock.GetElapsedTime(_started);
        if (IsRunning) IsVisible = _immediate || IsCancelling || elapsed >= TimeSpan.FromSeconds(2);
        Timing = $"Écoulé : {elapsed:mm\\:ss}";
        if (IsRunning && !IsIndeterminate && Percent > 0 && Percent < 100)
        {
            var remaining = TimeSpan.FromSeconds(Math.Min(86400, elapsed.TotalSeconds * (100 - Percent) / Percent));
            Timing += $" · Temps restant estimé : {remaining:mm\\:ss}";
        }
    }
    private sealed class CallbackProgress(Action<OperationProgress> report) : IProgress<OperationProgress>
    { public void Report(OperationProgress value) => report(value); }
}

public sealed partial class OperationStepViewModel(string key, string initialTitle) : ObservableObject
{
    public string Key { get; } = key;
    [ObservableProperty] private string title = initialTitle;
    [ObservableProperty] private string status = "Non lancée";
    [ObservableProperty] private string detail = string.Empty;
}
