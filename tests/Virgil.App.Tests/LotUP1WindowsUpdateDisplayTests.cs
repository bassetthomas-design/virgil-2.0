using System.Text.Json;
using Virgil.Contracts;
using Virgil.Core.Interventions;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotUP1WindowsUpdateDisplayTests
{
    private const string Identity = "3fa85f64-5717-4562-b3fc-2c963f66afa6:1";
    private const string Missing = "Offre absente ou modifiée. Relancez l’analyse.";

    [Theory]
    [InlineData("Mise à jour de la sÃ©lection disjointe", "Mise à jour de la sélection disjointe")]
    [InlineData("Titre Ãx invalide", "Titre Ãx invalide")]
    [InlineData("Mise Ã  jour de la sÃ©lection disjointe", "Mise à jour de la sélection disjointe")]
    [InlineData("Mise à jour de la sélection disjointe", "Mise à jour de la sélection disjointe")]
    [InlineData("DÃ©finitions dâ€™antivirus", "Définitions d’antivirus")]
    public async Task Display_repairs_only_titles_with_a_valid_round_trip(string title, string expected)
    {
        var runner = new ProbeRunner { Catalog = new(true, false, [new(Identity, title, false, false, false, false)]) };
        var backend = new WindowsUpdateSequenceBackend(runner, null!, null!, () => "");
        var steps = await backend.WindowsPlanAsync(default);
        var offer = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<UpdateSequenceStep>>(steps), step => step.Id == "WU:" + Identity);
        Assert.EndsWith(" : " + expected, offer.Title);
    }

    [Theory]
    [Trait("Category", "Windows")]
    [InlineData("Mise à jour de la sélection disjointe pour Microsoft Defender Antivirus – KB2267602", true, Missing, true, 1)]
    [InlineData("Mise à jour de la sélection disjointe pour Microsoft Defender Antivirus – KB2267602", false, Missing, false, 1)]
    [InlineData("Mise à jour cumulative pour Windows", true, Missing, false, 0)]
    [InlineData("Mise à jour de la plateforme Microsoft Defender Antivirus – KB4052623", true, Missing, false, 0)]
    [InlineData("Mise à jour des définitions Microsoft Defender Antivirus", true, "Installation indisponible.", false, 0)]
    public async Task Absent_software_offer_is_current_only_for_verified_defender_definitions(
        string title, bool current, string message, bool verified, int probeCalls)
    {
        var directory = Directory.CreateTempSubdirectory("virgil-up1-");
        try
        {
            var runner = new ProbeRunner { Current = current };
            var helper = new FakeHelper(message);
            var store = new ElevatedHelperRequestStore(() => directory.FullName, new ElevatedProtocolRoot(),
                new ElevatedProtocolFiles(), () => Guid.NewGuid().ToByteArray(), () => DateTimeOffset.UtcNow);
            var backend = new WindowsUpdateSequenceBackend(runner, store, helper, () => "helper");
            backend.BeginExecution("953d332d-2707-4e27-bfc2-dcaa21ab3280");
            var step = new WindowsOffer(Identity, title, false, false, false, false).Step("Microsoft Update");
            var result = Assert.Single(await backend.ExecuteGroupAsync([step], default));

            Assert.Equal(verified, result.Succeeded);
            Assert.Equal(verified ? "à jour" : "à vérifier", result.VerifiedStatus);
            Assert.Equal(verified ? "Définitions Microsoft Defender déjà à jour." : message, result.Message);
            Assert.Equal(probeCalls, runner.DefenderCalls);
            Assert.Equal([InterventionId.PrepareMicrosoftUpdates, InterventionId.InstallMicrosoftUpdates], helper.Actions);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class ProbeRunner : IProcessRunner
    {
        public UpdateCatalog? Catalog { get; init; }
        public bool Current { get; init; }
        public int DefenderCalls { get; private set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            if (request.Arguments.Last().Contains("Get-MpComputerStatus", StringComparison.Ordinal))
            {
                DefenderCalls++;
                return Task.FromResult(new ProcessRunResult(0,
                    JsonSerializer.Serialize(new DefenderVersions("1.467.197.0", "1.1.1.0", "4.18.1.0", Current)), ""));
            }

            Assert.Contains("Microsoft.Update.Session", request.Arguments.Last());
            return Task.FromResult(new ProcessRunResult(0, JsonSerializer.Serialize(Catalog), ""));
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException();
    }

    private sealed class FakeHelper(string message) : IElevatedProcessLauncher
    {
        public List<InterventionId> Actions { get; } = [];

        public async Task<int> RunElevatedAsync(string helper, string requestPath, CancellationToken token)
        {
            var request = JsonSerializer.Deserialize<ElevatedInterventionRequest>(await File.ReadAllTextAsync(requestPath, token))!;
            Actions.Add(request.ActionId);
            var prepare = request.ActionId == InterventionId.PrepareMicrosoftUpdates;
            var output = prepare ? "VIRGIL|restore-point|OK|42"
                : "VIRGIL|update-item|RESULT|" + JsonSerializer.Serialize(new DriverUpdateOutcome(Identity, "software", "à vérifier", message));
            var result = new ElevatedInterventionResult
            {
                ActionId = request.ActionId, Nonce = request.Nonce, Status = InterventionStatus.Completed,
                StartedAt = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow, SummaryOutput = output
            };
            await File.WriteAllTextAsync(request.ResultPath, JsonSerializer.Serialize(result), token);
            return 0;
        }
    }
}
