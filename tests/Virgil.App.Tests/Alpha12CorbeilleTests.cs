using System.Xml.Linq;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class Alpha12CorbeilleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecycleCanBeConfirmedWithoutPhraseOrCancelled(bool cancel)
    {
        var fixture = new CleanupViewModelTests.Fixture();
        var definition = Assert.Single(CleanupZoneCatalog.CreateDefault(), zone => zone.Id == CleanupZoneId.RecycleBin);
        var recycle = new PersonalFolderPolicy(new EmptyCleanupSource()).Apply(
            new CleanupZonePreview(definition, DateTimeOffset.UtcNow, 3, 3, 1024, 0, [], []));
        fixture.Previews.Items = [CleanupSelectionTests.Preview(CleanupClassification.Cleanable), recycle];
        await fixture.Analyze();
        fixture.Vm.SelectAllCommand.Execute(null);
        var pending = fixture.Run();
        try
        {
            Assert.True(fixture.Vm.IsValidationOpen);
            Assert.False(fixture.Vm.RequiresCriticalConfirmation);
            Assert.Empty(fixture.Vm.ExpectedCriticalConfirmation);
            Assert.Equal("Corbeille : vidage irréversible via l'API Windows dès « CONFIRMER LA SÉLECTION ».", fixture.Vm.ValidationWarning);

            var xml = XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "src/Virgil.App/Views/CleanupReviewWindow.xaml"));
            Assert.Single(xml.Descendants(), node => node.Name.LocalName == "StackPanel" &&
                (string?)node.Attribute("Visibility") == "{Binding RequiresCriticalConfirmation, Converter={StaticResource BooleanToVisibilityConverter}}");

            if (cancel) fixture.Vm.CancelDecisionCommand.Execute(null);
            else fixture.Vm.ExecuteDecisionCommand.Execute(null);
            await pending;
            Assert.Equal(cancel ? new[] { "Cancel:RecycleBin", "Cancel:UserTemporaryFiles" }
                : new[] { "Execute:RecycleBin", "Execute:UserTemporaryFiles" }, fixture.Actions.Order);
        }
        finally
        {
            if (fixture.Vm.IsValidationOpen) fixture.Vm.CancelDecisionCommand.Execute(null);
            await pending;
        }
    }
}
