using System.IO;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC23NettoyageAppTests
{
    private const CleanupZoneId Old = CleanupZoneId.WindowsOld;
    private const CleanupZoneId Components = CleanupZoneId.WindowsComponentStore;
    private const CleanupZoneId Wu = CleanupZoneId.WindowsUpdateCache;
    private const CleanupZoneId Do = CleanupZoneId.DeliveryOptimizationCache;
    private const CleanupZoneId Temp = CleanupZoneId.UserTemporaryFiles;
    private const string Personal = "Dossier personnel inclus : ces fichiers seront supprimés définitivement. Vérifiez l'arbre puis répondez OUI.";
    private const string Previous = "Windows.old inclus : l'ancienne installation de Windows sera supprimée définitivement et vous ne pourrez plus revenir à la version précédente de Windows. Tout ce qui reste dans Windows.old, y compris les anciens fichiers personnels de Windows.old\\Users, sera perdu : récupérez-les avant. Répondez OUI seulement si vous en êtes sûr.";
    private const string Both = "Dossier personnel et Windows.old inclus : ces fichiers seront supprimés définitivement et vous ne pourrez plus revenir à la version précédente de Windows. Tout ce qui reste dans Windows.old, y compris les anciens fichiers personnels de Windows.old\\Users, sera perdu : récupérez-les avant. Vérifiez l'arbre puis répondez OUI.";
    private static string F(long bytes) => ScanRules.FormatBytes(bytes);

    private static CleanupZonePreview Row(CleanupZoneId id, int count = 1, long bytes = 10, string? error = null)
    {
        var zone = CleanupZoneCatalog.CreateDefault().Single(z => z.Id == id);
        if (id == Old && count > 0) zone = zone with { IsExecutable = true, RequiresReinforcedConfirmation = true };
        return new(zone, DateTimeOffset.UtcNow, count, count, bytes, 0,
            id == Temp ? [new(id, Path.Combine(zone.RootPath, "a.tmp"), "a.tmp", bytes, DateTimeOffset.UtcNow, true, null)] : [],
            error is null ? [] : [error]);
    }

    private static CleanupZonePreview PersonalRow()
    {
        var row = Row(Temp);
        return row with { Definition = row.Definition with { IsPersonalFolder = true } };
    }

    private static async Task<CleanupViewModelTests.Fixture> Prepare(params CleanupZonePreview[] rows)
    {
        var fixture = new CleanupViewModelTests.Fixture(quarantine: new Store());
        fixture.Previews.Items = rows;
        await fixture.Analyze();
        foreach (var row in fixture.Vm.Groups.SelectMany(g => g.Rows)) row.IsSelected = true;
        return fixture;
    }

    [Fact]
    public void T15_SystemSummaries()
    {
        var group = new CleanupGroupItem(CleanupGroup.AVerifier, new[]
        {
            Row(Do, 0, 0), Row(Old, 0, 0), Row(Old, 0, 0, "x"), Row(Components, 1, 0),
            Row(Wu, 2, 7, "partielle"), Row(Temp, 2, 10)
        });
        var rows = group.Rows.ToDictionary(r => r.Preview.Definition.Id);
        Assert.Equal(5, rows.Count);
        Assert.False(rows[Do].CanSelect);
        void Check(CleanupZoneId id, string expected) =>
            Assert.Equal(expected + (rows[id].Preview.Definition.NeedsReview ? " · À vérifier" : ""), rows[id].Summary);
        Check(Do, "Rien à nettoyer pour l'instant (cache absent ou sans fichier)");
        Check(Old, "Non disponible : x");
        Check(Components, "Taille connue seulement après le nettoyage par Windows");
        Check(Wu, $"Au moins {F(7)} · taille partielle (droits administrateur requis pour tout lire)");
        Check(Temp, $"{F(10)} · 2 fichiers");
    }

    [Theory]
    [InlineData(Components)]
    [InlineData(Old)]
    public async Task T16_Warnings(CleanupZoneId id)
    {
        var f = await Prepare(Row(id));
        var pending = f.Run(true);
        Assert.True(f.Vm.IsValidationOpen);
        Assert.Equal(id == Old, f.Vm.RequiresCriticalConfirmation);
        if (id == Components)
            Assert.Equal("Fichiers : suppression définitive, aucune restauration possible.\nAnciennes mises à jour Windows : l'outil DISM peut durer de longues minutes, parfois plus d'une heure, et ne s'interrompt pas. N'éteignez pas et ne redémarrez pas le PC avant la fin.", f.Vm.ValidationWarning);
        else
        {
            Assert.Contains("Windows.old : suppression définitive de l'ancienne installation. Vous ne pourrez plus revenir à la version précédente de Windows. Tout ce qui reste dans Windows.old, y compris les anciens fichiers personnels de Windows.old\\Users, sera perdu : récupérez-les avant. Confirmez par OUI.", f.Vm.ValidationWarning);
            Assert.DoesNotContain("Dossier personnel", f.Vm.ValidationWarning);
        }
        f.Vm.CancelDecisionCommand.Execute(null);
        await pending;
    }

    [Fact]
    public async Task T17_ExcludeOldFromBulkSelection()
    {
        var f = await Prepare(Row(Temp), Row(Old), Row(Components, 1, 0));
        var rows = f.Vm.Groups.SelectMany(g => g.Rows).ToDictionary(r => r.Preview.Definition.Id);
        void Check()
        {
            Assert.True(rows[Old].CanSelect);
            Assert.False(rows[Old].IsSelected);
            Assert.True(rows[Temp].IsSelected);
            Assert.True(rows[Components].IsSelected);
        }
        f.Vm.DeselectAllCommand.Execute(null);
        f.Vm.SelectAllCommand.Execute(null);
        Check();
        f.Vm.DeselectAllCommand.Execute(null);
        foreach (var category in f.Vm.Categories) category.Selection.IsSelected = true;
        Check();
    }

    [Fact]
    public async Task T18_SeparateStepAndSessionTotals()
    {
        var f = await Prepare(Row(Wu), Row(Do));
        var status = new List<string>();
        f.Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(f.Vm.StatusText)) status.Add(f.Vm.StatusText);
        };
        f.Actions.Handler = (row, _) =>
        {
            var counted = row.Definition.Id == Wu;
            return Task.FromResult(new CleanupStepResult(row.Definition, CleanupStepStatus.Completed,
                counted ? 4 : 0, counted ? 500 : 5000, 0, 0, TimeSpan.Zero, [])
                { SpaceSummary = counted ? "S1" : "S2", FileCountUnavailable = !counted });
        };
        var pending = f.Run(true);
        f.Vm.ExecuteDecisionCommand.Execute(null);
        await pending;
        var steps = f.Vm.Operation.Steps.ToDictionary(s => s.Key);
        Assert.Equal("S1", steps[Wu.ToString()].Detail);
        Assert.Equal("S2", steps[Do.ToString()].Detail);
        var prefix = $"Rapport prêt : 4 fichiers supprimés définitivement ({F(500)} libérés), outils Windows : {F(5000)} libérés (nombre de fichiers non communiqué), corbeille : ";
        Assert.Contains(status, s => s.StartsWith(prefix, StringComparison.Ordinal));
        Assert.Contains(prefix, f.Vm.StatusText);
        Assert.Contains("Nettoyage par les outils Windows :", f.Vm.ReportText);
        Assert.DoesNotContain("0 fichiers supprimés définitivement", f.Vm.ReportText + f.Vm.StatusText);
    }

    [Fact]
    public void T20_CriticalNotices()
    {
        static string For(params CleanupZonePreview[] rows) =>
            CleanupViewModel.CriticalNoticeFor(rows);
        Assert.Equal(Personal, CleanupViewModel.PersonalNotice);
        Assert.Equal(Previous, CleanupViewModel.WindowsOldNotice);
        Assert.Equal(Both, CleanupViewModel.PersonalAndWindowsOldNotice);
        Assert.Equal(Personal, For(PersonalRow()));
        Assert.Equal(Previous, For(Row(Old)));
        Assert.DoesNotContain("Dossier personnel", For(Row(Old)));
        Assert.Equal(Both, For(PersonalRow(), Row(Old)));
        Assert.Equal(Personal, For(Row(CleanupZoneId.RecycleBin)));
    }

    [Theory]
    [InlineData(Old)]
    [InlineData(Temp)]
    public async Task T20_Validation(CleanupZoneId id)
    {
        var f = await Prepare(Row(id));
        var pending = f.Run(true);
        Assert.True(f.Vm.IsValidationOpen);
        Assert.Equal(id == Old, f.Vm.RequiresCriticalConfirmation);
        Assert.Equal(id == Old ? Previous : "", f.Vm.CriticalConfirmationNotice);
        f.Vm.CancelDecisionCommand.Execute(null);
        await pending;
    }

    [Fact]
    public async Task T21_ReduceAndReset()
    {
        var personal = PersonalRow();
        var f = await Prepare(personal, Row(Old));
        var pending = f.Run(true);
        Assert.Equal(Both, f.Vm.CriticalConfirmationNotice);
        var node = Assert.Single(f.Vm.Review!.Categories.SelectMany(c => c.Children),
            n => n.Title == personal.Definition.DisplayName);
        node.IsChecked = false;
        f.Vm.ExecuteDecisionCommand.Execute(null);
        await pending;
        Assert.Equal("Execute:WindowsOld", Assert.Single(f.Actions.Order));
        Assert.Equal(Previous, f.Vm.CriticalConfirmationNotice);
        Assert.DoesNotContain("Dossier personnel", f.Vm.ValidationWarning);
        await f.Vm.InitializeQuarantineCommand.ExecuteAsync(null);
        var purge = f.Vm.PurgeQuarantineCommand.ExecuteAsync(null);
        Assert.True(f.Vm.IsValidationOpen);
        Assert.Equal("", f.Vm.CriticalConfirmationNotice);
        f.Vm.CancelDecisionCommand.Execute(null);
        await purge;
    }

    private sealed class Store(bool expired = false) : IQuarantineStore
    {
        private readonly List<QuarantineEntry> _entries = [new(Guid.NewGuid(), "zone/old.tmp",
            new CleanupZoneDefinition(CleanupZoneId.UserTemporaryFiles, "Temp", "Temp", "zone", TimeSpan.Zero,
                CleanupRiskLevel.Low, "Attention", "Effet", "Documents", 0), 4, new string('A', 64),
            DateTimeOffset.UtcNow.AddDays(expired ? -8 : 0), DateTimeOffset.UtcNow.AddDays(expired ? -1 : 7))];
        public void AddFuture() => _entries.Add(_entries[0] with
        {
            Id = Guid.NewGuid(), OriginalPath = "zone/future.tmp", QuarantinedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(7)
        });
        public int Effects { get; private set; }
        public Action? BeforeRead { get; init; }
        public IReadOnlyList<QuarantineEntry> List()
        {
            BeforeRead?.Invoke();
            return _entries.ToArray();
        }
        public QuarantineEntry MoveToQuarantine(string path, CleanupZoneDefinition zone, DateTimeOffset now, int retentionDays) => throw new NotSupportedException();
        public string? ValidateRestore(QuarantineEntry entry) => null;
        public void Restore(QuarantineEntry entry) { Effects++; _entries.RemoveAll(e => e.Id == entry.Id); }
        public void Purge(QuarantineEntry entry) { Effects++; _entries.RemoveAll(e => e.Id == entry.Id); }
    }
}
