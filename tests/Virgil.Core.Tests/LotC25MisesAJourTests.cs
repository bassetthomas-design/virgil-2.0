using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC25MisesAJourTests
{
    private const int NotFound = unchecked((int)0x8A150014);
    private const string EmptyFr = "Aucun package installé ne correspond aux critères saisis.";
    private static readonly UpdateItem Package = new()
    {
        Id = "Microsoft.PowerShell", Name = "PowerShell 7.6.11.0-x64", InstalledVersion = "7.6.11.0",
        AvailableVersion = "7.7.1.0", SourceName = "winget", Scope = "Utilisateur ou machine"
    };

    private static string Row(string name, string id, string version, string source) =>
        $"{name,-25}{id,-29}{version,-9}{"7.7.1.0",-11}{source}";

    private static string Table(UpdateItem app, bool english = false) =>
        $"{(english ? "Name" : "Nom"),-25}{"ID",-29}{"Version",-9}{(english ? "Available" : "Disponible"),-11}Source\n" +
        new string('-', 72) + "\n" + Row(app.Name, app.Id, app.InstalledVersion, "winget");

    private sealed class Runner(Func<ProcessRunRequest, ProcessRunResult> respond) : IProcessRunner
    {
        public List<ProcessRunRequest> Runs { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            Runs.Add(request);
            return Task.FromResult(respond(request));
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Aucun lancement réel.");
    }

    private static ProcessRunResult Run(int code = 0, string text = "") => new(code, text, "");

    private static async Task<(UpdateSequenceStepResult Result, Runner Runner)> Execute(
        ProcessRunResult? upgrade = null, Func<string, ProcessRunResult>? list = null,
        ProcessRunResult? source = null, UpdateItem? app = null)
    {
        app ??= Package;
        var runner = new Runner(request => request.Arguments[0] switch
        {
            "--version" => Run(0, "v1.8.0"),
            "source" => source ?? Run(),
            "list" => list?.Invoke(request.Arguments[1]) ?? Run(0, Table(app)),
            "upgrade" => upgrade ?? Run(),
            "show" => Run(0, "Version\n-------\n7.7.1.0\n7.6.11.0"),
            _ => throw new InvalidOperationException(string.Join(" ", request.Arguments))
        });
        var backend = new WindowsUpdateSequenceBackend(runner, null!, null!, () => "", new WingetAvailabilityService(runner, ["winget.exe"]));
        var result = await backend.ExecuteAsync(new(app.Id, app.Name, UpdateComponent.Winget, app), default);
        return (result, runner);
    }

    [Fact]
    public async Task T6_Missing_machine_installation_stops_before_upgrade()
    {
        var app = Package with { Scope = "machine" };
        var (result, runner) = await Execute(list: _ => Run(NotFound, EmptyFr), app: app);

        Assert.Equal(["--version", "source update", "list --id", "list Microsoft.PowerShell", "list --name"],
            runner.Runs.Select(request => string.Join(" ", request.Arguments.Take(2))));
        Assert.DoesNotContain(runner.Runs, request => request.Arguments[0] is "upgrade" or "show");
        Assert.Equal(["list", "--id", app.Id, "--exact", "--source", "winget", "--scope", "machine",
            "--accept-source-agreements", "--disable-interactivity"], runner.Runs[2].Arguments);
        Assert.Equal(["list", app.Id, "--scope", "machine", "--accept-source-agreements", "--disable-interactivity"],
            runner.Runs[3].Arguments);
        Assert.Equal(["list", "--name", app.Name, "--scope", "machine", "--accept-source-agreements", "--disable-interactivity"],
            runner.Runs[4].Arguments);
        Assert.False(result.Succeeded);
        Assert.Equal("à vérifier", result.VerifiedStatus);
        Assert.False(result.WasUnavailable);
        Assert.False(result.RebootRequired);
        Assert.Equal("winget/Microsoft.PowerShell (machine) : installation introuvable par WinGet (identifiant exact, puis recherche par identifiant et par nom). Relancez l’analyse ; si l’application reste proposée, mettez-la à jour depuis le site de l’éditeur.",
            result.Message);
        Assert.Contains(" ; recherches=3 ; entrées=0", result.TechnicalDetails);
    }

    [Fact]
    public async Task T7_User_installation_found_by_name_retains_scope()
    {
        var app = Package with { Scope = "user" };
        var (_, runner) = await Execute(upgrade: Run(),
            list: query => query == "--name" ? Run(0, Table(app)) : Run(NotFound, EmptyFr), app: app);

        Assert.All(runner.Runs.Where(request => request.Arguments[0] == "list"), request =>
        {
            var args = request.Arguments;
            Assert.Single(args, arg => arg == "--scope");
            Assert.Single(args.Zip(args.Skip(1)), pair => pair is ("--scope", "user"));
        });
        var upgrade = Assert.Single(runner.Runs, request => request.Arguments[0] == "upgrade");
        Assert.Equal(["--version", "7.7.1.0", "--scope", "user"], upgrade.Arguments.TakeLast(4));
        Assert.DoesNotContain(runner.Runs.SelectMany(request => request.Arguments),
            arg => arg is "--all" or "--force" or "--include-unknown" or "--include-pinned" or "uninstall");
    }
}
