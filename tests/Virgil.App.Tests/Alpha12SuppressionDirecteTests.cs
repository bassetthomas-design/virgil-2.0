using System.Xml.Linq;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Xunit;
using static Virgil.Tests.TestRepositoryRoot;

namespace Virgil.Tests;

public sealed class Alpha12SuppressionDirecteTests
{
    [Fact]
    public async Task Selection_reports_file_and_recycle_totals_separately()
    {
        var f = new CleanupViewModelTests.Fixture();
        var temp = CleanupSelectionTests.Preview(CleanupClassification.Cleanable);
        var shader = temp with { Definition = temp.Definition with { Id = CleanupZoneId.DirectXShaderCache, DisplayName = "DirectX" } };
        var recycle = temp with { Definition = temp.Definition with { Id = CleanupZoneId.RecycleBin, DisplayName = "Corbeille", RequiresReinforcedConfirmation = true } };
        f.Previews.Items = [temp, shader, recycle];
        f.Actions.Handler = (preview, _) => Task.FromResult(new CleanupStepResult(preview.Definition,
            CleanupStepStatus.Completed, preview.Definition.Id == CleanupZoneId.RecycleBin ? 3 : 1, 1024, 0, 0, TimeSpan.Zero, []));
        await f.Analyze();
        foreach (var row in f.Vm.Groups.SelectMany(group => group.Rows))
            row.IsSelected = row.Preview.Definition.Id != CleanupZoneId.RecycleBin;

        var pending = f.Run();
        try
        {
            Assert.True(f.Vm.IsValidationOpen);
            Assert.Equal("Fichiers : suppression définitive, aucune restauration possible.", f.Vm.ValidationWarning);
            Assert.DoesNotContain("quarantaine", f.Vm.ValidationEffect, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("restauration", f.Vm.ValidationEffect, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            f.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }

        foreach (var row in f.Vm.Groups.SelectMany(group => group.Rows))
            row.IsSelected = true;
        pending = f.Run();
        try
        {
            Assert.True(f.Vm.IsValidationOpen);
            Assert.Equal("Corbeille : vidage irréversible via l'API Windows dès « CONFIRMER LA SÉLECTION ».", f.Vm.ValidationWarning);
            f.Vm.ExecuteDecisionCommand.Execute(null);
            await pending;
        }
        finally
        {
            if (f.Vm.IsValidationOpen)
                f.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }

        Assert.Contains("Nettoyage terminé.\n1 fichier supprimé définitivement (1 Ko libérés)\n1 fichier supprimé définitivement (1 Ko libérés)\nCorbeille vidée et vérifiée : 1 Ko libérés.\nRapport disponible.", f.Messages);
        var lines = f.Vm.ReportText.Replace("\r", "").Split('\n');
        Assert.Contains("Fichiers supprimés définitivement : 2 (2 Ko)", lines);
        Assert.Contains("Fichiers supprimés de la corbeille : 3", lines);
        Assert.Contains("Volume libéré : 3 Ko", lines);
        foreach (var id in new[] { temp.Definition.Id, shader.Definition.Id })
            Assert.Equal("1 fichier supprimé définitivement ; 0 non traités.",
                Assert.Single(f.Vm.Operation.Steps, step => step.Key == id.ToString()).Detail);
        Assert.Contains("Rapport prêt : 2 fichiers supprimés définitivement (2 Ko libérés), corbeille : 1 Ko libérés.", f.Vm.StatusText);
        var texts = f.Messages.Concat(f.Vm.Operation.Steps.Select(step => step.Detail))
            .Append(f.Vm.ReportText).Append(f.Vm.StatusText).Append(f.Vm.Operation.FinalSummary);
        Assert.All(texts, value => Assert.DoesNotContain("quarantaine", value, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Personal_selection_row_describes_irreversible_deletion()
    {
        var preview = CleanupSelectionTests.Preview(CleanupClassification.Cleanable);
        var row = new CleanupSelectionRow(preview with { Definition = preview.Definition with { IsPersonalFolder = true } });
        Assert.StartsWith("Dossier personnel — sélection ligne par ligne, confirmation critique, suppression définitive.\n", row.Details);
    }

    [Fact]
    public void Quarantine_panel_describes_legacy_items_and_keeps_manual_commands()
    {
        const string expected = "Anciens éléments mis en quarantaine par les versions précédentes de Virgil. Le Nettoyage supprime désormais directement et n'y ajoute plus rien : restaurez-les ou videz la quarantaine pour libérer l'espace.";
        var view = XDocument.Load(Path.Combine(FindRepositoryRoot(), "src", "Virgil.App", "Views", "CleanupView.xaml"));
        var ns = view.Root!.Name.Namespace;
        var panel = Assert.Single(view.Descendants(ns + "Expander"), element => (string?)element.Attribute("Header") == "Quarantaine");
        Assert.Equal(expected, (string?)panel.Descendants(ns + "TextBlock").First().Attribute("Text"));
        foreach (var command in new[] { "RefreshQuarantineCommand", "RestoreQuarantineCommand", "PurgeQuarantineCommand", "PurgeExpiredQuarantineCommand" })
            Assert.Contains(panel.Descendants(ns + "Button"), button => (string?)button.Attribute("Command") == "{Binding " + command + "}");
    }
}
