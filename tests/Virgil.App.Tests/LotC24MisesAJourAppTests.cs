using Virgil.Contracts;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC24MisesAJourAppTests
{
    private const string Failure = "Échec simulé C24.";
    private const string Details = "Id=app-a ; code=0x80070005";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task T18_T19_T20_Report_includes_execution_errors(bool unavailable, bool succeeded)
    {
        var message = unavailable ? WingetFailureText.CatalogMessage : succeeded ? "1.0 → 2.0" : Failure;
        var f = await RunAll(step => new(step, succeeded, false, message)
        {
            VerifiedStatus = succeeded ? "mis à jour" : "en erreur",
            WasUnavailable = unavailable,
            TechnicalDetails = Details
        });
        var error = "Même application : " + message;
        Assert.Equal(succeeded ? "- Aucune" : "- " + error, FirstReadableError(f));
        var report = Assert.IsType<ReportEntry>(f.History.Report);
        if (unavailable || succeeded) Assert.Empty(report.Errors);
        else Assert.Equal(error, Assert.Single(report.Errors));
        if (!unavailable)
        {
            var action = Assert.Single(report.ExecutedActions, action => action.Name == "Même application");
            Assert.Equal(Details, action.TechnicalDetails);
        }
    }

    [Fact]
    public async Task T21_Card_preserves_reboot_status()
    {
        var f = await RunAll(step => new(step, false, true, WingetFailureText.FinishRebootMessage(3010))
        {
            VerifiedStatus = "redémarrage nécessaire"
        });
        Assert.Equal("redémarrage nécessaire", Assert.Single(f.Vm.Operation.Steps, step => step.Key == "Winget:app-a").Status);
    }

    [Fact]
    public async Task T22_Single_execution_preserves_details_and_readable_error()
    {
        const string technical = "Id=Paquet ; code=0x8A150010";
        var f = new UpdatesSequenceViewModelTests.Fixture(scan: new SinglePackageScan());
        await f.Vm.ScanUpdatesCommand.ExecuteAsync(null);
        var app = Assert.Single(f.Vm.SingleCards, card => card.Key == "Winget:app-a");
        f.Backend.Handler = (step, _) => Task.FromResult(new UpdateSequenceStepResult(step, false, false, Failure)
        {
            VerifiedStatus = "en erreur",
            TechnicalDetails = technical
        });
        var pending = f.Vm.RunSingleCommand.ExecuteAsync(app.Step);
        f.Vm.ExecuteDecisionCommand.Execute(null);
        await pending;
        var report = Assert.IsType<ReportEntry>(f.History.Report);
        Assert.Equal(technical, Assert.Single(report.ExecutedActions).TechnicalDetails);
        Assert.Equal("- " + app.Title + " : " + app.Detail, FirstReadableError(f));
    }

    private sealed class SinglePackageScan : IUpdateScanService
    {
        public Task<UpdateScanReport> ScanAsync(UpdateScanRequest request, IProgress<string>? progress, CancellationToken token) =>
            Task.FromResult(new UpdateScanReport
            {
                Winget = new() { IsAvailable = true },
                Items = [new() { Id = "app-a", Name = "Même application", InstalledVersion = "1.0", AvailableVersion = "2.0" }]
            });
    }

    private static async Task<UpdatesSequenceViewModelTests.Fixture> RunAll(Func<UpdateSequenceStep, UpdateSequenceStepResult> execute)
    {
        var f = new UpdatesSequenceViewModelTests.Fixture(scan: new D1WingetIdentityTests.IdentityScan(false));
        f.Backend.Handler = (step, _) => Task.FromResult(execute(step));
        var pending = f.Vm.RunAllCommand.ExecuteAsync(null);
        foreach (var choice in f.Vm.SequenceChoices)
            choice.IsSelected = choice.Step.Id is "app-a" or "winget-final";
        f.Vm.ExecuteDecisionCommand.Execute(null);
        await pending;
        return f;
    }

    private static string FirstReadableError(UpdatesSequenceViewModelTests.Fixture fixture)
    {
        fixture.Vm.ViewReportCommand.Execute(null);
        var lines = fixture.Vm.ReportText.ReplaceLineEndings("\n").Split('\n');
        var heading = Array.IndexOf(lines, "Erreurs lisibles :");
        Assert.True(heading >= 0);
        return lines[heading + 1];
    }
}
