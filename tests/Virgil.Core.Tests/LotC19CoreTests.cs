using System.Text.Json;
using Virgil.Contracts;
using Virgil.Contracts.Diagnostic;
using Virgil.Core.Cleanup;
using Virgil.Core.Diagnostic;
using Virgil.Core.Processes;
using Virgil.Core.Status;
using Virgil.Core.Updates;
using Virgil.ElevatedHelper;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC19CoreTests
{
    private const int NotFound = unchecked((int)0x8A150014);
    private const string PackageId = "Microsoft.PowerShell";
    private const string Session = "953d332d-2707-4e27-bfc2-dcaa21ab3280";
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Winget_not_found_records_id_source_version_and_known_versions()
    {
        using var cancellation = new CancellationTokenSource();
        var runner = new Runner(request => request.Arguments[0] switch
        {
            "upgrade" => new(NotFound, "", ""),
            "show" => new(0, "Version\r\n-------\r\n7.7.0.0\r\n7.6.3.0\r\n", ""),
            _ => new(0, "v1.8.0", "")
        });

        var result = await Execute(runner, App(), cancellation.Token);

        Assert.False(result.Succeeded);
        Assert.Contains("Mise à jour non terminée : paquet introuvable dans cette source (code 0x8A150014). Relancez l'analyse.", result.Message);
        Assert.Contains("migration officielle", result.Message);
        Assert.Contains("MSI/MSIX/EXE", result.Message);
        Assert.Contains("https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows", result.Message);
        Assert.Equal("Id=Microsoft.PowerShell ; source=winget ; version demandée=7.7.0.0 ; code=0x8A150014 ; versions connues=7.7.0.0, 7.6.3.0", result.TechnicalDetails);
        var show = Assert.Single(runner.Calls, call => call.Request.Arguments[0] == "show");
        Assert.Equal(new[] { "show", "--id", PackageId, "--exact", "--source", "winget", "--versions",
            "--disable-interactivity", "--accept-source-agreements" }, show.Request.Arguments);
        Assert.Equal(TimeSpan.FromSeconds(60), show.Request.Timeout);
        Assert.Equal(cancellation.Token, show.Token);
        Assert.Single(runner.Calls, call => call.Request.Arguments[0] == "upgrade");
    }

    [Fact]
    public async Task Winget_not_found_with_unreadable_versions_says_not_read()
    {
        var runner = new Runner(request => request.Arguments[0] switch
        {
            "upgrade" => new(NotFound, "", ""),
            "show" => new(1, "Version\n-------\n7.7.0.0", ""),
            _ => new(0, "v1.8.0", "")
        });

        var result = await Execute(runner, App() with { SourceName = "" });

        Assert.False(result.Succeeded);
        Assert.Contains("non vérifiable", result.Message);
        Assert.Empty(runner.Calls);
        var scoped = await Execute(runner, App());
        Assert.False(scoped.Succeeded);
        Assert.Contains("0x8A150014", scoped.Message);
        Assert.EndsWith("versions connues=non lues", scoped.TechnicalDetails);
        Assert.Contains("--source", Assert.Single(runner.Calls, call => call.Request.Arguments[0] == "show").Request.Arguments);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("timeout-exception")]
    [InlineData("internal-cancellation")]
    [InlineData("io")]
    public async Task Diagnostic_failure_preserves_the_original_upgrade_error(string failure)
    {
        var runner = new Runner(request => request.Arguments[0] switch
        {
            "upgrade" => new(NotFound, "", ""),
            "show" => failure switch
            {
                "timeout" => new(0, "Version\n-------\n7.7.0.0", "", TimedOut: true),
                "timeout-exception" => throw new TimeoutException(),
                "internal-cancellation" => throw new OperationCanceledException(),
                _ => throw new IOException("diagnostic privé")
            },
            _ => new(0, "v1.8.0", "")
        });

        var result = await Execute(runner, App());

        Assert.False(result.Succeeded);
        Assert.Contains("paquet introuvable dans cette source (code 0x8A150014)", result.Message);
        Assert.Contains("https://learn.microsoft.com/powershell/scripting/install/installing-powershell-on-windows", result.Message);
        Assert.DoesNotContain("diagnostic privé", result.Message);
        Assert.EndsWith("code=0x8A150014 ; versions connues=non lues", result.TechnicalDetails);
        Assert.Single(runner.Calls, call => call.Request.Arguments[0] == "upgrade");
        Assert.Single(runner.Calls, call => call.Request.Arguments[0] == "show");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task User_cancellation_during_diagnostic_is_propagated(bool throws)
    {
        using var cancellation = new CancellationTokenSource();
        var runner = new Runner(request =>
        {
            if (request.Arguments[0] == "upgrade") return new(NotFound, "", "");
            if (request.Arguments[0] != "show") return new(0, "v1.8.0", "");
            cancellation.Cancel();
            if (throws) cancellation.Token.ThrowIfCancellationRequested();
            return new(-1, "", "", Cancelled: true);
        });

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Execute(runner, App(), cancellation.Token));
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.Single(runner.Calls, call => call.Request.Arguments[0] == "show");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3010)]
    public async Task Other_failure_codes_run_no_diagnostic_command(int code)
    {
        var runner = new Runner(request => request.Arguments[0] == "upgrade"
            ? new(code, "", "") : new(0, "v1.8.0", ""));

        var result = await Execute(runner, App());

        Assert.DoesNotContain(runner.Calls, call => call.Request.Arguments[0] == "show");
        Assert.Equal(code == 0, result.Succeeded);
        Assert.Equal(code == 3010, result.RebootRequired);
    }

    [Fact]
    public async Task Success_message_names_the_application()
    {
        var runner = new Runner(_ => new(0, "v1.8.0", ""));
        var first = await Execute(runner, App());
        var second = await Execute(runner, App() with { Id = "Microsoft.PowerToys", Name = "PowerToys" });

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.EndsWith("Application mise à jour : PowerShell 7.", first.Message);
        Assert.EndsWith("Application mise à jour : PowerToys.", second.Message);
    }

    [Theory]
    [InlineData("7.7.0", "7.7.0.0", true)]
    [InlineData("7.7", "7.7.0.0", true)]
    [InlineData("7.7.0.1", "7.7.0.0", false)]
    [InlineData("1.0-beta", "1.0", false)]
    [InlineData("1.0", "1.0", true)]
    [InlineData(null, "1.0", false)]
    public async Task Version_check_accepts_equivalent_numeric_forms(string? installed, string expected, bool confirmed)
    {
        var runner = new Runner(_ => new(0, ListOutput(installed), ""));
        var check = VersionCheck(runner);
        var result = await check.CheckAsync("winget.exe", App() with { AvailableVersion = expected },
            WingetAvailabilityService.GetCapabilities("1.8"), default);

        Assert.Equal(confirmed, result.Confirmed);
        Assert.Equal(installed, result.InstalledVersion);
    }

    [Fact]
    public async Task Version_check_runs_through_process_runner()
    {
        var runner = new Runner(_ => new(0, ListOutput("7.7.0.0"), ""));
        var constructor = Assert.Single(typeof(WingetInstalledVersionCheck).GetConstructors());
        Assert.Equal(typeof(IProcessRunner), Assert.Single(constructor.GetParameters()).ParameterType);
        var check = VersionCheck(runner);
        var result = await check.CheckAsync("winget.exe", App(), WingetAvailabilityService.GetCapabilities("1.8"), default);

        Assert.True(result.Confirmed);
        Assert.Equal(new[] { "list", "--id", PackageId, "--exact", "--source", "winget", "--accept-source-agreements", "--disable-interactivity" },
            Assert.Single(runner.Calls).Request.Arguments);
    }

    [Fact]
    public async Task Unrelated_new_restore_point_is_not_reported_as_created()
    {
        var existing = Point(20, "Sauvegarde existante", -2);
        var unrelated = Point(21, "Sauvegarde externe", -5);
        var commands = new RestoreCommands([existing], [existing, unrelated]);

        var result = await EnsureRestorePoint(commands);

        Assert.True(result.Success);
        Assert.DoesNotContain("VIRGIL|restore-point|OK|21", result.Output);
        Assert.Contains("VIRGIL|restore-point|OK|20", result.Output);
        Assert.Contains("VIRGIL|restore-point|INFO|point existant du", result.Output);
        Assert.Contains("(Sauvegarde existante) réutilisé", result.Output);
        Assert.Equal(1, commands.Creates);
    }

    [Fact]
    public async Task Created_point_with_session_description_wins_over_other_new_points()
    {
        var commands = new RestoreCommands([],
            [Point(21, "Virgil mises à jour " + Session, -5), Point(22, "Sauvegarde externe", -1)]);

        var result = await EnsureRestorePoint(commands);

        Assert.True(result.Success);
        Assert.Equal("VIRGIL|restore-point|OK|21", result.Output);
        Assert.Equal(1, commands.Creates);
    }

    [Fact]
    public void Cleanup_estimate_counts_advanced_items_to_verify()
    {
        var storage = Enumerable.Range(1, 4)
            .Select(index => new CleanupStorageReviewItem($"Dossier/fichier-{index}", $"Fichier {index}", "Fichier",
                10, Now, CleanupClassification.ReviewOnly, "À vérifier")).ToArray();
        var summary = CleanupEstimateService.Summarize(new(Now,
            [Zone(CleanupZoneId.OldDownloads, 3), Zone(CleanupZoneId.SoftwareLeftovers, 2)], new(Now, storage, [], []), [], []));

        Assert.Equal(4, summary.ReviewItemCount);
        Assert.Equal(5, ReadCount(summary, "AdvancedItemCount"));
        Assert.Equal(9, ReadCount(summary, "ItemsToVerifyCount"));
    }

    [Fact]
    public void Cleanup_detail_never_shows_zero_items_when_bytes_are_to_verify()
    {
        var summary = CleanupEstimateService.Summarize(new(Now,
            [Zone(CleanupZoneId.OldDownloads, 1)], new(Now, [], [], []), [], []));
        var empty = CleanupEstimateService.Summarize(new(Now, [], new(Now, [], [], []), [], []));

        Assert.True(summary.AdvancedPotentialBytes > 0);
        Assert.EndsWith("· 1 éléments à revoir", SystemStatusText.CleanupDetail(summary));
        Assert.EndsWith("· 0 éléments à revoir", SystemStatusText.CleanupDetail(empty));
    }

    [Theory]
    [InlineData("Microsoft-Windows-DistributedCOM (12)")]
    [InlineData("DistributedCOM (3)")]
    [InlineData("distributedcom")]
    public void Only_distributedcom_errors_propose_no_update(string source)
    {
        var issue = AnalyzeErrors([source]);

        Assert.Equal(DiagnosticSuggestion.None, issue.Suggestion);
        Assert.Contains("fréquentes et le plus souvent sans gravité", issue.Description);
    }

    [Theory]
    [InlineData("Microsoft-Windows-DistributedCOM (9)", "Kernel-Power (3)")]
    [InlineData("Kernel-Power (12)", null)]
    public void Mixed_or_other_error_sources_keep_the_update_suggestion(string first, string? second)
    {
        Assert.Equal(DiagnosticSuggestion.Updates, AnalyzeErrors(second is null ? [first] : [first, second]).Suggestion);
    }

    private static UpdateItem App() => new()
    {
        Id = PackageId,
        Name = "PowerShell 7",
        InstalledVersion = "7.6.10.0",
        AvailableVersion = "7.7.0.0",
        SourceName = "winget"
    };

    private static Task<UpdateSequenceStepResult> Execute(Runner runner, UpdateItem app, CancellationToken token = default)
    {
        var backend = new WindowsUpdateSequenceBackend(runner, null!, null!, () => "",
            new WingetAvailabilityService(runner, ["winget.exe"]));
        return backend.ExecuteAsync(new(app.Id, app.Name, UpdateComponent.Winget, app), token);
    }

    private static WingetInstalledVersionCheck VersionCheck(Runner runner)
    {
        var constructor = typeof(WingetInstalledVersionCheck).GetConstructors().Single();
        Func<ProcessRunRequest, CancellationToken, Task<ProcessRunResult>> readList = runner.RunAsync;
        return Assert.IsType<WingetInstalledVersionCheck>(constructor.Invoke(
            [constructor.GetParameters()[0].ParameterType == typeof(IProcessRunner) ? runner : (object)readList]));
    }

    private static string ListOutput(string? installed) => installed is null ? "" :
        $"{"Nom",-16}{"Id",-26}{"Version",-14}Source\n" + new string('-', 65)
        + $"\n{"PowerShell 7",-16}{PackageId,-26}{installed,-14}winget";

    private static object Point(int sequenceNumber, string description, int minutes) =>
        new { SequenceNumber = sequenceNumber, Description = description, CreationTime = Now.AddMinutes(minutes) };

    private static Task<(bool Success, string Output, string Detail)> EnsureRestorePoint(RestoreCommands commands) =>
        UpdateRestorePoint.EnsureAsync(new()
        {
            ActionId = InterventionId.PrepareMicrosoftUpdates,
            RestoreSessionId = Session
        }, commands, default, null, new FixedClock(), (_, _) => Task.CompletedTask);

    private static CleanupZonePreview Zone(CleanupZoneId id, int count) =>
        new(new(id, id.ToString(), "Zone", "Racine", TimeSpan.Zero, CleanupRiskLevel.Low, "", "", "", 1)
            { Classification = CleanupClassification.AdvancedCleanable }, Now, count, count, 10 * count, 0, [], []);

    private static int ReadCount(CleanupScanInfo summary, string name) =>
        Assert.IsType<int>(typeof(CleanupScanInfo).GetProperty(name)?.GetValue(summary));

    private static DiagnosticIssue AnalyzeErrors(string[] sources)
    {
        var signals = DiagnosticAnalysisTests.Signals() with
        {
            Errors = DiagnosticValue<WindowsErrorSummary>.Available(new(12, sources))
        };
        return Assert.Single(DiagnosticAnalyzer.Analyze(DiagnosticAnalysisTests.Healthy(), signals).Issues,
            issue => issue.Id == "windows.errors");
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RestoreCommands(object[] before, object[] after) : IElevatedCommandRunner
    {
        private bool _initialRead;
        public int Creates { get; private set; }

        public Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec request)
        {
            var script = request.Arguments.Last();
            if (script == UpdateRestorePoint.ReadScript)
            {
                var response = _initialRead ? after : before;
                _initialRead = true;
                return Task.FromResult(new ElevatedCommandResult(0, JsonSerializer.Serialize(response), ""));
            }
            Assert.Contains("Checkpoint-Computer", script);
            Creates++;
            return Task.FromResult(new ElevatedCommandResult(0, "", ""));
        }
    }

    private sealed class Runner(Func<ProcessRunRequest, ProcessRunResult> run) : IProcessRunner
    {
        public List<(ProcessRunRequest Request, CancellationToken Token)> Calls { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken)
        {
            Calls.Add((request, cancellationToken));
            if (request.Arguments[0] == "list" && Calls.Any(c => c.Request.Arguments[0] == "--version"))
            {
                var id = request.Arguments[2];
                var updated = Calls.Any(c => c.Request.Arguments[0] == "upgrade" && c.Request.Arguments.Contains(id));
                return Task.FromResult(new ProcessRunResult(0, $"Name {"Id",-24} Version\n---------------------------------------\nApp  {id,-24} {(updated ? "7.7.0.0" : "7.6.10.0")}", ""));
            }
            return Task.FromResult(run(request));
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Lancement inattendu.");
    }
}
