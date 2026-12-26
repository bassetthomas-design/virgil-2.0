using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Startup;

namespace Virgil.App.ViewModels;

public partial class StartupViewModel : ObservableObject
{
    private readonly IStartupInventorySource _source;
    private readonly StartupChangeService _changes;
    private readonly IConfirmationService _confirmation;
    private StartupChange? _pending;
    private string? _backupId;
    [ObservableProperty] private IReadOnlyList<StartupItem> items = Array.Empty<StartupItem>();
    [ObservableProperty] private IReadOnlyList<StartupRow> rows = Array.Empty<StartupRow>();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMicrosoftTasks))]
    [NotifyPropertyChangedFor(nameof(MicrosoftTasksHeader))]
    private IReadOnlyList<StartupRow> microsoftTaskRows = Array.Empty<StartupRow>();
    [ObservableProperty] private StartupRow? selectedRow;
    [ObservableProperty] private StartupRow? selectedMicrosoftRow;
    [ObservableProperty] private string status = "Inventaire en lecture seule.";
    [ObservableProperty] private bool isRefreshing;
    [ObservableProperty] private bool isChanging;
    [ObservableProperty] private StartupItem? selectedItem;
    [ObservableProperty] private bool isConfirmationOpen;
    [ObservableProperty] private bool confirmationAccepted;
    [ObservableProperty] private string confirmationText = string.Empty;

    public StartupViewModel(IStartupInventorySource source, StartupChangeService changes, IConfirmationService confirmation)
    {
        _source = source;
        _changes = changes;
        _confirmation = confirmation;
    }

    public bool HasMicrosoftTasks => MicrosoftTaskRows.Count > 0;
    public string MicrosoftTasksHeader => $"Tâches planifiées Microsoft ({MicrosoftTaskRows.Count})";

    partial void OnSelectedRowChanged(StartupRow? value)
    {
        if (value is not null) SelectedMicrosoftRow = null;
        SelectedItem = (value ?? SelectedMicrosoftRow)?.Item;
    }

    partial void OnSelectedMicrosoftRowChanged(StartupRow? value)
    {
        if (value is not null) SelectedRow = null;
        SelectedItem = (value ?? SelectedRow)?.Item;
    }

    public string SelectionDetails => SelectedItem?.ApprovalTarget is null
        ? "Lecture seule : cette source de démarrage n'est pas modifiable depuis Virgil." : "Autorisation modifiable après confirmation.";
    public string RestoreHint => _backupId is null ? "Aucune sauvegarde de modification disponible dans cette session." : "Restaurer l’instantané sauvegardé avant la modification.";
    private bool CanModify() => SelectedItem?.ApprovalTarget is not null && !IsChanging && !IsConfirmationOpen;
    private bool CanRestore() => _backupId is not null && !IsChanging && !IsConfirmationOpen;
    partial void OnSelectedItemChanged(StartupItem? value) { OnPropertyChanged(nameof(SelectionDetails)); NotifyActions(); }
    partial void OnIsChangingChanged(bool value) => NotifyActions();
    partial void OnIsConfirmationOpenChanged(bool value) => NotifyActions();
    private void NotifyActions()
    {
        EnableCommand.NotifyCanExecuteChanged(); DisableCommand.NotifyCanExecuteChanged(); RestoreCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(RestoreHint));
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            var inventory = await _source.ReadAsync(CancellationToken.None);
            Items = inventory.Items;
            var groups = inventory.Items.ToLookup(item =>
                item.TaskFolder?.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) == true,
                item => new StartupRow(item));
            Rows = groups[false].ToArray();
            MicrosoftTaskRows = groups[true].ToArray();
            Status = inventory.Warnings.Count == 0 ? $"{Items.Count} éléments au démarrage." : string.Join(" ", inventory.Warnings.Distinct());
        }
        catch (Exception) { Status = "Impossible de lire les éléments au démarrage."; }
        finally { IsRefreshing = false; }
    }

    [RelayCommand(CanExecute = nameof(CanModify))] private Task EnableAsync() => PrepareAsync(true);
    [RelayCommand(CanExecute = nameof(CanModify))] private Task DisableAsync() => PrepareAsync(false);
    private async Task PrepareAsync(bool enabled)
    {
        if (IsChanging || IsConfirmationOpen) return;
        var target = SelectedItem?.ApprovalTarget;
        if (target is null) { Status = "Lecture seule : cette source de démarrage n’est pas modifiable depuis Virgil."; return; }
        try
        {
            var change = await _changes.PreviewAsync(target, enabled);
            if (change is null) { Status = "Autorisation absente ou non prise en charge : aucune modification proposée."; return; }
            ShowConfirmation(change, (enabled ? "Activer" : "Désactiver") + " au démarrage : " + target.ValueName);
        }
        catch (Exception) { Status = "Impossible de préparer cette modification. Aucune entrée modifiée."; }
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreAsync()
    {
        if (IsChanging || IsConfirmationOpen) return;
        if (_backupId is null) { Status = "Aucune sauvegarde à restaurer dans cette session."; return; }
        try
        {
            var change = await _changes.PreviewRestoreAsync(_backupId);
            if (change is null) { Status = "La sauvegarde n’a pas pu être vérifiée. Aucune modification."; return; }
            ShowConfirmation(change, "Restaurer l’autorisation précédente : " + change.Target.ValueName);
        }
        catch (Exception) { Status = "Impossible de préparer la restauration. Aucune entrée modifiée."; }
    }

    private void ShowConfirmation(StartupChange change, string title)
    {
        _pending = change;
        ConfirmationAccepted = false;
        var scope = change.Target.Hive == StartupApprovalHive.CurrentUser ? "Compte actuel" : "Tous les comptes";
        var path = Items.FirstOrDefault(item => item.ApprovalTarget == change.Target)?.Path ?? "Chemin indisponible";
        ConfirmationText = title + "\nPortée : " + scope + "\nSource : StartupApproved / " + change.Target.Kind + "\nChemin : " + path + "\nL’entrée et sa commande seront conservées. Une sauvegarde vérifiée et un point de restauration sont obligatoires avant l’écriture. Si une protection échoue, la modification sera bloquée. Le nouvel état s’appliquera aux prochaines ouvertures de session.";
        IsConfirmationOpen = true;
    }

    [RelayCommand]
    private void CancelConfirmation()
    {
        if (IsChanging) return;
        _pending = null;
        IsConfirmationOpen = false;
        ConfirmationAccepted = false;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        if (!IsConfirmationOpen || !ConfirmationAccepted || _pending is null || IsChanging) return;
        IsChanging = true;
        var change = _pending;
        try
        {
            var preview = StartupChangeService.CreatePreview(change);
            var plan = _confirmation.Issue(preview, new(ConfirmationLevel.Reinforced, null));
            IsConfirmationOpen = false;
            _pending = null;
            var result = await _changes.ExecuteAsync(change, plan);
            if (result.BackupId is not null) { _backupId = result.BackupId; NotifyActions(); }
            await RefreshAsync();
            Status = result.Message;
        }
        catch (Exception) { Status = "La modification n’a pas abouti. Actualisez pour vérifier l’état ; les sauvegardes sont conservées."; }
        finally { IsChanging = false; ConfirmationAccepted = false; }
    }
}

public sealed class StartupRow(StartupItem item)
{
    private readonly StartupAdvice _advice = StartupAdviceClassifier.Classify(item);

    public StartupItem Item { get; } = item;
    public string Name => Item.Name;
    public string StateText => Item.State + " · " + (Item.Source switch
    {
        "Compte actuel · Registre Run" => "Registre, compte actuel",
        "Tous les comptes · Registre Run (32 bits)" or "Tous les comptes · Registre Run (64 bits)" => "Registre, tous les comptes",
        "Clé Run (stratégie)" => "Registre, stratégie",
        "Dossier Démarrage · Compte actuel" => "Dossier Démarrage, compte actuel",
        "Dossier Démarrage · Tous les comptes" => "Dossier Démarrage, tous les comptes",
        "Compte actuel · Appli Microsoft Store" => "Application du Microsoft Store",
        "Tâche à l’ouverture de session" => "Tâche planifiée, à l’ouverture de session",
        "Tâche au démarrage de Windows" => "Tâche planifiée, au démarrage de Windows",
        _ => Item.Source
    });

    public string RecommendationText => _advice.RecommendationText;
    public string ImpactText => _advice.ImpactText;
    public string ReasonText => _advice.Reason;

    public string DetailsText =>
        EntryDetails + $"\nRecommandation : {RecommendationText}\nRaison : {ReasonText}\nImpact estimé : {ImpactText}";

    private string EntryDetails =>
        $"Chemin ou commande : {Item.Path}\nÉditeur : {Item.Publisher}\nSignature : {Item.Signature}\nSource technique : {Item.Source}"
        + (string.IsNullOrEmpty(Item.TaskFolder) ? string.Empty : $"\nDossier de la tâche : {Item.TaskFolder}");
}
