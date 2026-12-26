using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Actions;
using Virgil.Core.Diagnostic;
using Virgil.Core.Startup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC20AppTests
{
    private const string NoUpdate = "Aucune mise à jour d'application détectée au dernier scan approfondi (Windows Update et pilotes non comptés) : aucune action proposée par Virgil.";
    private static readonly StartupItem Example =
        new("Exemple", "Compte actuel · Registre Run", "exemple.exe", "Activé", "Éditeur", "Non vérifiée", "Non mesuré");

    [Fact]
    public void Diagnostic_row_uses_the_issue_recommendation()
    {
        var issue = new DiagnosticIssue("windows.errors", "Erreurs Windows", "Événements observés.", 2, 10, "errors");
        Property(issue, "Recommendation").SetValue(issue, "Vérification conseillée.");
        Assert.Equal("Vérification conseillée.", new DiagnosticFindingRow(issue, [], _ => Task.CompletedTask).Recommendation);
        Property(issue, "Recommendation").SetValue(issue, null);
        Assert.Equal("Aucune action proposée : ces événements sont fréquents et le plus souvent sans gravité.",
            new DiagnosticFindingRow(issue, [], _ => Task.CompletedTask).Recommendation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Diagnostic_without_updates_shows_no_update_button(bool detected)
    {
        var clock = TimeProvider.System;
        var module = new DiagnosticModule(new DiagnosticSampler(new UnusedSource(), clock), gate: new ConfirmationService(clock));
        var vm = new DiagnosticViewModel(module, clock);
        var number = DiagnosticValue<double>.Available(10);
        var snapshot = new DiagnosticSnapshot(DateTimeOffset.UnixEpoch, new(number, [], number, number, number),
            new(number, number, number, number, number, number), [], [], [], []);
        var signals = DiagnosticSignals.Unavailable with
        {
            Errors = DiagnosticValue<WindowsErrorSummary>.Available(new(12, ["Kernel-Power (12)"]))
        };
        var method = typeof(DiagnosticAnalyzer).GetMethod(nameof(DiagnosticAnalyzer.Analyze),
            [typeof(DiagnosticSnapshot), typeof(DiagnosticSignals), typeof(DiagnosticSnapshot), typeof(bool)]);
        Assert.NotNull(method);
        vm.ApplyFindings(Assert.IsType<DiagnosticFindings>(method.Invoke(null, [snapshot, signals, null, detected])));
        var row = Assert.Single(vm.Findings);
        if (detected)
            Assert.Equal("Mettre à jour…", Assert.Single(row.Actions).Title);
        else
        {
            Assert.Empty(row.Actions);
            Assert.Equal(NoUpdate, row.Recommendation);
        }
    }

    [Theory]
    [InlineData("Compte actuel · Registre Run", "Registre, compte actuel")]
    [InlineData("Tous les comptes · Registre Run (32 bits)", "Registre, tous les comptes")]
    [InlineData("Tous les comptes · Registre Run (64 bits)", "Registre, tous les comptes")]
    [InlineData("Clé Run (stratégie)", "Registre, stratégie")]
    [InlineData("Dossier Démarrage · Compte actuel", "Dossier Démarrage, compte actuel")]
    [InlineData("Dossier Démarrage · Tous les comptes", "Dossier Démarrage, tous les comptes")]
    [InlineData("Compte actuel · Appli Microsoft Store", "Application du Microsoft Store")]
    [InlineData("Tâche à l’ouverture de session", "Tâche planifiée, à l’ouverture de session")]
    [InlineData("Tâche au démarrage de Windows", "Tâche planifiée, au démarrage de Windows")]
    [InlineData("Run", "Run")]
    public async Task Startup_source_in_simple_words(string source, string expected)
    {
        var vm = await Startup(Example with { Source = source, State = "État inconnu" });
        Assert.Equal("État inconnu · " + expected, Read<string>(Assert.Single(Rows(vm, "Rows")), "StateText"));
    }

    [Fact]
    public async Task Startup_rows_show_name_state_and_collapsed_details()
    {
        const string folder = @"\Microsoft\Windows\Foo\";
        const string details = "Chemin ou commande : exemple.exe\nÉditeur : Éditeur\nSignature : Non vérifiée\nSource technique : Compte actuel · Registre Run";
        var vm = await Startup(Example, TaskItem("Tâche", folder));
        var row = Assert.Single(Rows(vm, "Rows"));
        Assert.Equal("Exemple", Read<string>(row, "Name"));
        Assert.Equal("Activé · Registre, compte actuel", Read<string>(row, "StateText"));
        Assert.Equal(details + "\nRecommandation : À vérifier\nRaison : Entrée non reconnue : à vérifier avant toute modification.\nImpact estimé : Inconnu",
            Read<string>(row, "DetailsText"));
        Assert.Equal(details + "\nDossier de la tâche : " + folder
            + "\nRecommandation : À conserver\nRaison : Tâche planifiée Microsoft : à conserver.\nImpact estimé : Inconnu",
            Read<string>(Assert.Single(Rows(vm, "MicrosoftTaskRows")), "DetailsText"));
    }

    [Fact]
    public async Task Microsoft_tasks_are_grouped_apart()
    {
        var vendor = TaskItem("Éditeur", @"\Vendor\");
        var windows = TaskItem("Windows", @"\Microsoft\Windows\X\");
        var office = TaskItem("Office", @"\microsoft\Office\");
        var vm = await Startup(Example, vendor, windows, office);
        Assert.Equal(new[] { Example, vendor }, Rows(vm, "Rows").Select(row => Read<StartupItem>(row, "Item")));
        Assert.Equal(new[] { windows, office }, Rows(vm, "MicrosoftTaskRows").Select(row => Read<StartupItem>(row, "Item")));
        Assert.True(Read<bool>(vm, "HasMicrosoftTasks"));
        Assert.Equal("Tâches planifiées Microsoft (2)", Read<string>(vm, "MicrosoftTasksHeader"));
        Assert.Equal(4, vm.Items.Count);
        Assert.Equal("4 éléments au démarrage.", vm.Status);
        Assert.False(Read<bool>(await Startup(Example, vendor), "HasMicrosoftTasks"));
    }

    [Fact]
    public async Task Selecting_a_row_clears_the_other_list_and_drives_selected_item()
    {
        var registry = Example with { ApprovalTarget = new(StartupApprovalHive.CurrentUser, Virgil.Core.Startup.StartupApprovalKind.Run, Example.Name) };
        var task = TaskItem("Windows", @"\Microsoft\");
        var vm = await Startup(registry, task);
        var main = Property(vm, "SelectedRow");
        var microsoft = Property(vm, "SelectedMicrosoftRow");
        var mainRow = Assert.Single(Rows(vm, "Rows"));
        var microsoftRow = Assert.Single(Rows(vm, "MicrosoftTaskRows"));
        main.SetValue(vm, mainRow);
        Assert.Same(registry, vm.SelectedItem);
        Assert.True(vm.DisableCommand.CanExecute(null));
        microsoft.SetValue(vm, microsoftRow);
        Assert.Null(main.GetValue(vm));
        Assert.Same(task, vm.SelectedItem);
        Assert.Equal("Lecture seule : cette source de démarrage n'est pas modifiable depuis Virgil.", vm.SelectionDetails);
        Assert.False(vm.DisableCommand.CanExecute(null));
        main.SetValue(vm, mainRow);
        Assert.Null(microsoft.GetValue(vm));
        Assert.Same(registry, vm.SelectedItem);
        main.SetValue(vm, null);
        Assert.Null(vm.SelectedItem);
    }

    [Fact]
    public void Startup_view_is_a_simple_list_with_collapsed_details()
    {
        var root = TestRepositoryRoot.FindRepositoryRoot();
        var view = XDocument.Load(Path.Combine(root, "src", "Virgil.App", "Views", "StartupView.xaml"));
        var ns = view.Root!.Name.Namespace;
        var grids = view.Descendants(ns + "DataGrid").ToArray();
        Assert.Equal(2, grids.Length);
        var expander = Assert.Single(view.Descendants(ns + "Expander"));
        Assert.Equal("False", (string?)expander.Attribute("IsExpanded"));
        Assert.Equal("{Binding MicrosoftTasksHeader}", (string?)expander.Attribute("Header"));
        Assert.Equal("{Binding HasMicrosoftTasks, Converter={StaticResource BoolVisibility}}", (string?)expander.Attribute("Visibility"));
        Assert.Equal(ns + "DockPanel", expander.Parent!.Name);
        var main = Assert.Single(grids, grid => !grid.Ancestors().Contains(expander));
        var group = Assert.Single(grids, grid => grid.Ancestors().Contains(expander));
        Assert.Equal("{Binding Rows}", (string?)main.Attribute("ItemsSource"));
        Assert.Equal("{Binding MicrosoftTaskRows}", (string?)group.Attribute("ItemsSource"));
        foreach (var grid in grids)
        {
            Assert.Equal("VisibleWhenSelected", (string?)grid.Attribute("RowDetailsVisibilityMode"));
            var columns = grid.Descendants(ns + "DataGridTextColumn");
            Assert.Equal(new[] { "Nom|{Binding Name}|*", "État|{Binding StateText}|2*",
                    "Recommandation|{Binding RecommendationText}|*", "Impact estimé|{Binding ImpactText}|*" },
                columns.Select(column => string.Join("|", (string?)column.Attribute("Header"),
                    (string?)column.Attribute("Binding"), (string?)column.Attribute("Width"))));
            var details = Assert.Single(grid.Descendants(ns + "TextBlock"));
            Assert.Equal("{Binding DetailsText}", (string?)details.Attribute("Text"));
            Assert.Equal("Wrap", (string?)details.Attribute("TextWrapping"));
        }
    }

    private static async Task<StartupViewModel> Startup(params StartupItem[] items)
    {
        var vm = new StartupViewModel(new Inventory(items), null!, new ConfirmationService(TimeProvider.System));
        await vm.RefreshAsync();
        return vm;
    }

    // Permet l'exécution sur la base avant l'ajout des nouvelles propriétés.
    private static PropertyInfo Property(object target, string name)
    {
        var property = target.GetType().GetProperty(name);
        Assert.NotNull(property);
        return property;
    }

    private static T Read<T>(object target, string name) => Assert.IsType<T>(Property(target, name).GetValue(target));

    private static IEnumerable<object> Rows(StartupViewModel vm, string name) =>
        Assert.IsAssignableFrom<IEnumerable>(Property(vm, name).GetValue(vm)).Cast<object>();

    private static StartupItem TaskItem(string name, string folder)
    {
        var item = Example with { Name = name };
        Property(item, "TaskFolder").SetValue(item, folder);
        return item;
    }

    private sealed class Inventory(StartupItem[] items) : IStartupInventorySource
    {
        public Task<StartupInventory> ReadAsync(CancellationToken token) => Task.FromResult(new StartupInventory(items, []));
    }

    private sealed class UnusedSource : IDiagnosticSource
    {
        public Task<DiagnosticReading> ReadAsync(CancellationToken token) => throw new InvalidOperationException("Mesure inattendue.");
    }
}
