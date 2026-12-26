using Virgil.App.ViewModels;
using Virgil.Core.Actions;
using Virgil.Core.Startup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotSt1StartupAdviceTests
{
    private const string Modifiable = "Autorisation modifiable après confirmation.";
    private const string ReadOnly = "Lecture seule : cette source de démarrage n'est pas modifiable depuis Virgil.";
    private static readonly StartupItem Steam = new("Steam", "Compte actuel · Registre Run", "steam.exe", "Activé",
        "Éditeur inconnu", "Non vérifiée", "Impact au démarrage non mesuré",
        new(StartupApprovalHive.CurrentUser, StartupApprovalKind.Run, "Steam"));
    private static readonly StartupItem TaskEntry = new("Tâche", "Tâche au démarrage de Windows", "task.exe", "Désactivé",
        "Microsoft", "Non vérifiée", "Impact au démarrage non mesuré", TaskFolder: @"\Microsoft\Windows\X\");

    [Fact]
    public async Task Refresh_exposes_advice_in_both_lists_and_preserves_selection_details()
    {
        var vm = CreateModel(new StartupBackend());
        await vm.RefreshAsync();

        var steam = Assert.Single(vm.Rows);
        Assert.Same(Steam, Read<StartupItem>(steam, "Item"));
        Assert.Equal("Steam", Read<string>(steam, "Name"));
        Assert.Equal("Activé · Registre, compte actuel", Read<string>(steam, "StateText"));
        AssertAdvice(steam, "Désactivation possible", "Application de confort : elle reste disponible si vous l’ouvrez vous-même.", "Moyen");

        var task = Assert.Single(vm.MicrosoftTaskRows);
        Assert.Same(TaskEntry, Read<StartupItem>(task, "Item"));
        Assert.Equal("Tâche", Read<string>(task, "Name"));
        Assert.Equal("Désactivé · Tâche planifiée, au démarrage de Windows", Read<string>(task, "StateText"));
        AssertAdvice(task, "À conserver", "Tâche planifiée Microsoft : à conserver.", "Inconnu");
        Assert.True(vm.HasMicrosoftTasks);
        Assert.Equal("Tâches planifiées Microsoft (1)", vm.MicrosoftTasksHeader);

        Assert.Equal(ReadOnly, vm.SelectionDetails);
        vm.SelectedRow = steam;
        Assert.Equal(Modifiable, vm.SelectionDetails);
        vm.SelectedMicrosoftRow = task;
        Assert.Null(vm.SelectedRow);
        Assert.Same(TaskEntry, vm.SelectedItem);
        Assert.Equal(ReadOnly, vm.SelectionDetails);
    }

    [Fact]
    public async Task Canceling_disable_after_refresh_never_writes_or_creates_protections()
    {
        var backend = new StartupBackend();
        var vm = CreateModel(backend);
        await vm.RefreshAsync();
        vm.SelectedRow = Assert.Single(vm.Rows);

        Assert.True(vm.DisableCommand.CanExecute(null));
        await vm.DisableCommand.ExecuteAsync(null);
        Assert.True(vm.IsConfirmationOpen);
        vm.ConfirmationAccepted = true;
        vm.CancelConfirmationCommand.Execute(null);
        await vm.ConfirmCommand.ExecuteAsync(null);

        Assert.False(vm.IsConfirmationOpen);
        Assert.False(vm.ConfirmationAccepted);
        Assert.False(vm.RestoreCommand.CanExecute(null));
        Assert.Equal(0, backend.Writes);
        Assert.Equal(0, backend.Backups);
        Assert.Equal(0, backend.RestorePoints);
    }

    private static void AssertAdvice(object row, string recommendation, string reason, string impact)
    {
        Assert.Equal(recommendation, Read<string>(row, "RecommendationText"));
        Assert.Equal(reason, Read<string>(row, "ReasonText"));
        Assert.Equal(impact, Read<string>(row, "ImpactText"));
        Assert.EndsWith($"\nRecommandation : {recommendation}\nRaison : {reason}\nImpact estimé : {impact}", Read<string>(row, "DetailsText"));
    }

    private static StartupViewModel CreateModel(StartupBackend backend)
    {
        var confirmation = new ConfirmationService(TimeProvider.System);
        return new StartupViewModel(new Inventory(), new StartupChangeService(backend, backend, confirmation), confirmation);
    }

    private static T Read<T>(object target, string name) => Assert.IsType<T>(target.GetType().GetProperty(name)?.GetValue(target));

    private sealed class Inventory : IStartupInventorySource
    {
        public Task<StartupInventory> ReadAsync(CancellationToken token) => Task.FromResult(new StartupInventory([TaskEntry, Steam], []));
    }

    private sealed class StartupBackend : IStartupApprovalStore, IStartupRestorePointService
    {
        public int Writes { get; private set; }
        public int Backups { get; private set; }
        public int RestorePoints { get; private set; }

        public Task<string?> ReadAsync(StartupApprovalTarget target, CancellationToken token) =>
            Task.FromResult<string?>("020000000000000000000000");

        public Task<string?> SaveVerifiedBackupAsync(StartupBackup backup, CancellationToken token)
        {
            Backups++;
            return Task.FromResult<string?>("backup");
        }

        public Task<StartupBackup?> ReadBackupAsync(string id, CancellationToken token) => Task.FromResult<StartupBackup?>(null);

        public Task<bool> WriteIfUnchangedAsync(StartupApprovalTarget target, string expected, string value, CancellationToken token)
        {
            Writes++;
            return Task.FromResult(true);
        }

        public Task<bool> CreateAndVerifyAsync(CancellationToken token)
        {
            RestorePoints++;
            return Task.FromResult(true);
        }
    }
}
