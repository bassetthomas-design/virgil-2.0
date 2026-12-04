using System.Xml.Linq;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

[Trait("Category", "Windows")]
public sealed class Alpha11NettoyageTests
{
    [Theory]
    [InlineData("")]
    [InlineData("oui")]
    public async Task Corbeille_et_zone_temporaire_executees_sans_phrase(string phrase)
    {
        var f = CreateFixture(DateTimeOffset.UtcNow);
        await ConfirmSelection(f, phrase);
        Assert.Equal(new[] { "Execute:RecycleBin", "Execute:UserTemporaryFiles" }, f.Actions.Order);
        Assert.Equal(1, f.Confirmation.Calls);
        Assert.Contains("Nettoyage terminé.", f.Vm.StatusText);
        Assert.Contains("Corbeille", f.Vm.ReportText);
        Assert.Contains(f.Messages, message => message.StartsWith("Nettoyage terminé.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Le_texte_saisi_est_sans_effet_sur_la_selection_corbeille()
    {
        var exact = CreateFixture(DateTimeOffset.UtcNow);
        await ConfirmSelection(exact, null);
        Assert.Equal(new[] { "Execute:RecycleBin", "Execute:UserTemporaryFiles" }, exact.Actions.Order);

        var refused = CreateFixture(DateTimeOffset.UtcNow);
        await ConfirmSelection(refused, "");
        Assert.Equal(new[] { "Execute:RecycleBin", "Execute:UserTemporaryFiles" }, refused.Actions.Order);
    }

    [Fact]
    public async Task Analyse_expiree_ne_presente_pas_de_validation()
    {
        var f = CreateFixture(DateTimeOffset.UtcNow - CleanupExecutionService.PreviewValidity - TimeSpan.FromMinutes(1));
        await f.Analyze();
        f.Vm.SelectAllCommand.Execute(null);
        var pending = f.Run();
        try
        {
            Assert.False(f.Vm.IsValidationOpen);
            await pending;
            Assert.Equal("Analyse expirée : relancez l'analyse avant de nettoyer.", f.Vm.StatusText);
            Assert.Empty(f.Actions.Order);
            Assert.Equal(0, f.Confirmation.Calls);
        }
        finally
        {
            if (f.Vm.IsValidationOpen) f.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }
    }

    private static async Task ConfirmSelection(CleanupViewModelTests.Fixture f, string? phrase)
    {
        var xml = XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src/Virgil.App/Views/CleanupView.xaml"));
        var review = XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src/Virgil.App/Views/CleanupReviewWindow.xaml"));
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var confirmation = Assert.Single(review.Descendants(p + "Button"), b => (string?)b.Attribute("AutomationProperties.AutomationId") == "CleanupReviewYesButton");
        Assert.Equal("OUI", (string?)confirmation.Attribute("Content"));
        Assert.Equal("{Binding ExecuteDecisionCommand}", (string?)confirmation.Attribute("Command"));
        Assert.Contains(xml.Descendants(p + "Button"), b => (string?)b.Attribute("Command") == "{Binding SelectAllCommand}");

        await f.Analyze();
        f.Vm.SelectAllCommand.Execute(null);
        var pending = f.Run();
        try
        {
            Assert.True(f.Vm.IsValidationOpen);
            Assert.Equal("CONFIRMER LA SÉLECTION", f.Vm.ExecuteZoneLabel);
            f.Vm.CriticalConfirmationText = phrase ?? f.Vm.ExpectedCriticalConfirmation;
            f.Vm.ExecuteDecisionCommand.Execute(null);
        }
        finally
        {
            if (f.Vm.IsValidationOpen) f.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }
    }

    private static CleanupViewModelTests.Fixture CreateFixture(DateTimeOffset generatedAt)
    {
        var recycle = Assert.Single(CleanupZoneCatalog.CreateDefault(), z => z.Id == CleanupZoneId.RecycleBin);
        var f = new CleanupViewModelTests.Fixture();
        f.Previews.Items =
        [
            CleanupSelectionTests.Preview(CleanupClassification.Cleanable) with { GeneratedAt = generatedAt },
            new CleanupZonePreview(recycle with { IsPersonalFolder = true }, generatedAt, 3, 3, 1024, 0, [], [])
        ];
        return f;
    }
}
