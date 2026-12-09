using System.Globalization;
using System.Text.Json;
using Virgil.Contracts;
using Virgil.Core.Interventions;
using Virgil.Core.Updates;
using Virgil.ElevatedHelper;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC21CoreTests
{
    private const string Session = "953d332d-2707-4e27-bfc2-dcaa21ab3280";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Preexisting_recent_point_is_reported_as_reused()
    {
        var point = Point(20, "Sauvegarde existante", -5);
        var output = await Ensure(new([point], [point]));
        Assert.Contains("VIRGIL|restore-point|OK|20", output);
        Assert.Contains("VIRGIL|restore-point|INFO|point existant du ", output);
        Assert.Contains("(Sauvegarde existante) réutilisé", output);
        Assert.DoesNotContain("retenu", output);
    }

    [Fact]
    public async Task New_unrelated_point_is_reported_as_retained_not_reused()
    {
        var previous = Point(20, "Sauvegarde existante", -10);
        var output = await Ensure(new([previous], [previous, Point(21, "Sauvegarde externe", -1)]));
        var date = Now.AddMinutes(-1).ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.GetCultureInfo("fr-FR"));
        Assert.Contains("VIRGIL|restore-point|OK|21", output.Split('\n'));
        Assert.Contains($"VIRGIL|restore-point|INFO|point apparu pendant la création du {date} (Sauvegarde externe) retenu : description différente de celle de la session", output.Split('\n'));
        Assert.DoesNotContain("réutilisé", output);
    }

    [Fact]
    public async Task New_point_with_null_description_is_retained_with_empty_parentheses()
    {
        var previous = Point(20, "Sauvegarde existante", -10);
        var output = await Ensure(new([previous], [previous, Point(21, null, -1)]));
        Assert.Contains("() retenu : description différente de celle de la session", output);
    }

    [Fact]
    public async Task Session_point_is_still_created_and_selected_without_info_line() =>
        Assert.Equal("VIRGIL|restore-point|OK|21", await Ensure(new([], [Point(21, "Virgil mises à jour " + Session, -1)])));

    [Theory, Trait("Category", "Windows")]
    [InlineData(true, "Point de restauration retenu (numéro 42).")]
    [InlineData(false, "Point de restauration vérifié (numéro 42).")]
    public async Task Backend_opens_the_restore_message_with_retained_when_an_info_note_exists(bool withNote, string opening)
    {
        const string note = "point existant du 09/12/2026 (Sauvegarde existante) réutilisé";
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new ElevatedHelperRequestStore(() => directory, new ElevatedProtocolRoot(),
                new ElevatedProtocolFiles(), () => Guid.NewGuid().ToByteArray(), () => DateTimeOffset.UtcNow);
            var output = "VIRGIL|restore-point|OK|42" + (withNote ? "\nVIRGIL|restore-point|INFO|" + note : "");
            var backend = new WindowsUpdateSequenceBackend(null!, store, new Helper(output), () => "helper");
            backend.BeginExecution(Session);
            var results = await backend.ExecuteGroupAsync([new("defender", "Defender", UpdateComponent.Defender)], default);
            var restore = Assert.Single(results, result => result.Step.Component == UpdateComponent.Restore);
            Assert.StartsWith(opening, restore.Message);
            if (withNote) Assert.Contains(note, restore.Message);
        }
        finally { Directory.Delete(directory, true); }
    }
    private static object Point(int sequenceNumber, string? description, int minutes) =>
        new { SequenceNumber = sequenceNumber, Description = description, CreationTime = Now.AddMinutes(minutes) };
    private static async Task<string> Ensure(RestoreCommands commands)
    {
        var result = await UpdateRestorePoint.EnsureAsync(new()
        {
            ActionId = InterventionId.PrepareMicrosoftUpdates, RestoreSessionId = Session
        }, commands, default, null, new FixedClock(), (_, _) => Task.CompletedTask);
        Assert.True(result.Success);
        Assert.Equal(1, commands.Creates);
        return result.Output;
    }
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class RestoreCommands(object[] before, object[] after) : IElevatedCommandRunner
    {
        public int Creates { get; private set; }
        public Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec request)
        {
            var script = request.Arguments.Last();
            if (script == UpdateRestorePoint.ReadScript)
                return Task.FromResult(new ElevatedCommandResult(0, JsonSerializer.Serialize(Creates == 0 ? before : after), ""));
            Assert.Contains("Checkpoint-Computer", script);
            Creates++;
            return Task.FromResult(new ElevatedCommandResult(0, "", ""));
        }
    }
    private sealed class Helper(string output) : IElevatedProcessLauncher
    {
        public async Task<int> RunElevatedAsync(string helper, string requestPath, CancellationToken token)
        {
            var request = JsonSerializer.Deserialize<ElevatedInterventionRequest>(await File.ReadAllTextAsync(requestPath, token))!;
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
