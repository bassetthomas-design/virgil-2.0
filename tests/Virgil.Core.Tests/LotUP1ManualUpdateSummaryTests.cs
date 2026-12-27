using Virgil.Contracts;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotUP1ManualUpdateSummaryTests
{
    [Fact]
    public void Remaining_lists_manual_items_by_source_without_technical_text()
    {
        var winrar = new UpdateSequenceStep("RARLab.WinRAR",
            "WinRAR 7.23.0 → 7.30.0 (portée inconnue) • winget/RARLab.WinRAR", UpdateComponent.Winget);
        var steam = new UpdateSequenceStep("Steam", "Steam", UpdateComponent.Launcher);
        var defender = new UpdateSequenceStep("defender", "Signatures Microsoft Defender", UpdateComponent.Defender);
        var drivers = new[]
        {
            Driver("device:1", "oem1.inf 34.0 • NVIDIA — https://www.nvidia.com"),
            Driver("device:2", "oem2.inf 34.1 • NVIDIA — https://www.nvidia.com"),
            Driver("device:3", "oem3.inf 12.0 • Intel — https://www.intel.com"),
            Driver("device:4", "oem4.inf 1.0 • Realtek — MSI • https://www.msi.com"),
            Driver("device:5", "oem5.inf 3.0 • MSI — https://www.msi.com"),
            Driver("BIOS", "BIOS : information seulement"),
            Driver("drivers-unoffered", "Fournisseurs détectés : NVIDIA, Intel, Realtek, MSI.")
        };
        var result = new UpdateSequenceResult(false, false, false,
            [new(winrar, false, false, "Aucun installeur compatible (0x8A150010)."),
             new(steam, false, false, LauncherCardSummary.NoSession) { VerifiedStatus = LauncherCardSummary.Unsupported },
             new(defender, true, false, "Version à vérifier."),
             StoreUpdateService.PartialCard("Bibliothèque partielle."),
             .. drivers.Select(step => new UpdateSequenceStepResult(step, false, false, "Informations.")
                 { WasSkipped = true, VerifiedStatus = DriverCardSummary.Unsupported })], "")
        {
            UnsupportedApplications = [new() { Name = "Logiciel hors WinGet", Id = "Logiciel.HorsWinget" }]
        };

        var remaining = ManualUpdateSummary.BuildRemaining(result,
            [new(UpdateComponent.Defender, "à jour", "version à vérifier")], new() { Errors = ["Inventaire incomplet"] },
            [winrar, steam, .. drivers], false);

        Assert.Equal([
            "WinRAR — en échec",
            "Autres logiciels — à vérifier manuellement",
            "Microsoft Store — à vérifier",
            "Steam — à faire dans Steam",
            "Pilotes NVIDIA — à vérifier chez le fabricant",
            "Pilotes Intel — à vérifier chez le fabricant",
            "Pilotes Realtek — à vérifier chez le fabricant",
            "Pilotes MSI — à vérifier chez le fabricant"
        ], remaining);
    }

    [Fact]
    public void Remaining_includes_pending_offers_and_blocked_sources_once()
    {
        var available = new UpdateItem { Id = "Example.Editor", Name = "Éditeur 3.0", Status = UpdateItemStatus.Available };
        var update = new UpdateSequenceStep("WU:id", "Microsoft Update • Logiciel recommandé : Offre", UpdateComponent.Windows);
        var definition = update with { Id = "WU:def", Title = "Microsoft Update • Logiciel recommandé : Mise à jour des définitions Microsoft Defender Antivirus" };
        var nvidia = Driver("device:1", "oem1.inf • NVIDIA");
        var result = new UpdateSequenceResult(false, false, false,
            [new(update, false, false, "Offre toujours présente") { VerifiedStatus = "reste à installer" },
             new(definition, true, false, "Définitions Microsoft Defender déjà à jour.") { VerifiedStatus = "à jour" },
             new(nvidia with { Id = "WU:driver", InformationOnly = false }, false, false, "Pilote en erreur.")], "");

        var remaining = ManualUpdateSummary.BuildRemaining(result,
            [new(UpdateComponent.MicrosoftUpdate, "en erreur", ""), new(UpdateComponent.Defender, "en erreur", "")],
            new() { Winget = new() { IsAvailable = true }, Items = [available] },
            [new(available.Id, available.Name, UpdateComponent.Winget, available), nvidia], true);

        Assert.Equal([
            "Éditeur — non sélectionné", "Microsoft Defender — à vérifier",
            "Windows Update — à faire dans Windows Update", "NVIDIA — à vérifier",
            "Redémarrage de Windows — à faire vous-même"
        ], remaining);
    }

    [Fact]
    public void Verified_definitions_and_read_only_steps_leave_nothing_to_do()
    {
        var result = new UpdateSequenceResult(false, false, false,
            [new(new("WU:def", "Définitions Microsoft Defender Antivirus", UpdateComponent.Windows), true, false, "")
                { VerifiedStatus = "à jour" },
             new(new("winget-final", "Contrôle final en lecture seule", UpdateComponent.WingetFinal), false, false, ""),
             new(new("pending-reboot", "Vérifier le redémarrage en attente", UpdateComponent.PendingReboot), true, false, "")], "");
        Assert.Empty(ManualUpdateSummary.BuildRemaining(result,
            [new(UpdateComponent.Windows, "à jour", ""), new(UpdateComponent.PendingReboot, "indisponible", "")],
            null, [new("restore", "Point de restauration", UpdateComponent.Restore)], false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Remaining_keeps_other_offers_and_real_failures_with_a_current_source(bool reverse)
    {
        var windows = new UpdateSequenceStep("WU:one", "Mise à jour Windows", UpdateComponent.Windows);
        var defender = new UpdateSequenceStep("defender", "Signatures Microsoft Defender", UpdateComponent.Defender);
        UpdateSequenceStepResult[] outcomes =
        [
            new(windows, true, false, "") { VerifiedStatus = "à jour" },
            new(windows with { Id = "WU:two" }, false, false, "Non lancée") { WasSkipped = true },
            new(defender, false, false, "") { VerifiedStatus = "en erreur" }
        ];
        if (reverse) Array.Reverse(outcomes);

        var result = new UpdateSequenceResult(false, false, false, outcomes, "");
        var remaining = ManualUpdateSummary.BuildRemaining(result,
            [new(UpdateComponent.Windows, "à jour", ""), new(UpdateComponent.Defender, "à jour", "")],
            null, [windows with { Id = "WU:three" }], false);
        Assert.Equal(["Microsoft Defender — à vérifier", "Windows Update — à faire dans Windows Update"], remaining);
    }

    [Theory]
    [InlineData("WinRAR 7.23.0 → 7.30.0 (portée inconnue) • winget/RARLab.WinRAR", "WinRAR")]
    [InlineData("Éditeur WU:3fa85f64-5717-4562-b3fc-2c963f66afa6:1 — https://example.com", "Éditeur")]
    [InlineData("Éditeur 3fa85f64-5717-4562-b3fc-2c963f66afa6", "Éditeur")]
    [InlineData("Logiciel https://example.com 3.4.0", "Logiciel")]
    [InlineData("Application avec un nom beaucoup trop long pour le bilan", "Application avec un nom beaucoup trop")]
    [InlineData("Pilote Advanced Micro Devices", "AMD")]
    public void Short_name_removes_technical_suffixes(string title, string name) =>
        Assert.Equal(name, ManualUpdateSummary.ShortName(title));

    [Fact]
    public void Groups_drivers_by_provider_without_urls()
    {
        Assert.Equal(["Pilotes NVIDIA — information", "Pilotes Intel — information", "Pilotes Realtek — information",
                      "Pilotes MSI — information", "Pilotes AMD — information", "Pilotes Autres fabricants — information"],
            ManualUpdateSummary.GroupDrivers(["Pilote NVIDIA — https://example.com", "oem8.inf • NVIDIA",
                "Pilote Intel", "oem9.inf • Realtek — MSI", "Pilote MSI", "Pilote Advanced Micro Devices", "Pilote fabricant inconnu"]));
    }

    private static UpdateSequenceStep Driver(string id, string name) =>
        new(id, name, UpdateComponent.Driver) { InformationOnly = true };
}
