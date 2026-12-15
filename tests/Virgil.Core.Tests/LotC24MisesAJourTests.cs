using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC24MisesAJourTests
{
    private const int NotFound = unchecked((int)0x8A150014);
    private const string EmptyFr = "Aucun package installé ne correspond aux critères saisis.";
    private const string EmptyEn = "No installed package found matching input criteria.";
    private const string Key = "winget/Microsoft.PowerShell (portée inconnue) : ";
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

    [Theory]
    [InlineData(false, EmptyFr)]
    [InlineData(true, EmptyEn)]
    public async Task T1_T2_T3_Exact_miss_falls_back_to_name(bool english, string empty)
    {
        var (result, runner) = await Execute(Run(NotFound, empty),
            query => query == "--name" ? Run(0, Table(Package, english)) : Run(NotFound, empty));
        Assert.Equal(new[] { "--version", "source update", "list --id", "list Microsoft.PowerShell", "list --name",
            "upgrade --id", "list --id", "list Microsoft.PowerShell", "list --name", "show --id" },
            runner.Runs.Select(request => string.Join(" ", request.Arguments.Take(2))));
        Assert.Equal(new[] { "source", "update", "--disable-interactivity" }, runner.Runs[1].Arguments);
        Assert.Equal(new[] { "list", "--id", Package.Id, "--exact", "--source", "winget",
            "--accept-source-agreements", "--disable-interactivity" }, runner.Runs[2].Arguments);
        Assert.Equal(new[] { "list", Package.Id, "--accept-source-agreements", "--disable-interactivity" }, runner.Runs[3].Arguments);
        Assert.Equal(new[] { "list", "--name", Package.Name, "--accept-source-agreements", "--disable-interactivity" }, runner.Runs[4].Arguments);
        Assert.False(result.Succeeded);
        Assert.False(result.WasUnavailable);
        Assert.Equal("en erreur", result.VerifiedStatus);
        Assert.Contains("7.6.11.0 → 7.6.11.0 (cible 7.7.1.0). " + WingetFailureText.MissingIdentityMessage(Package), result.Message);
        Assert.Contains("https://learn.microsoft.com/powershell/", result.Message);
        Assert.Equal("Id=Microsoft.PowerShell ; source=winget ; version demandée=7.7.1.0 ; code=0x8A150014 ; versions connues=7.7.1.0, 7.6.11.0\n" + empty,
            result.TechnicalDetails);
        AssertSafe(runner);

        var conservative = new Runner(request => request.Arguments[1] == "--name" ? Run(0, Table(Package)) : Run(0, empty));
        await new WingetInstalledVersionCheck(conservative).CheckAsync("winget.exe", Package, WingetCapabilities.Conservative, default);
        Assert.Equal(3, conservative.Runs.Count);
        Assert.All(conservative.Runs, request => Assert.DoesNotContain(request.Arguments,
            argument => argument is "--accept-source-agreements" or "--disable-interactivity"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T4_T5_Without_one_match_no_upgrade(bool duplicate)
    {
        var second = Row("PowerShell 7-x64", Package.Id, "7.5.5.0", "winget");
        var (result, runner) = await Execute(list: query => duplicate && query == Package.Id
            ? Run(0, Table(Package) + "\n" + second) : Run(NotFound, EmptyFr));
        Assert.False(result.Succeeded);
        Assert.Equal("à vérifier", result.VerifiedStatus);
        Assert.Equal(Key + (duplicate
            ? "2 installations trouvées pour cet identifiant ; Virgil ne choisit pas à votre place. Désinstallez l’entrée en trop dans Paramètres > Applications installées, puis relancez Tout mettre à jour."
            : "installation introuvable par WinGet (identifiant exact, puis recherche par identifiant et par nom). Relancez l’analyse ; si l’application reste proposée, mettez-la à jour depuis le site de l’éditeur."), result.Message);
        Assert.StartsWith("Id=Microsoft.PowerShell ; source=winget ; version demandée=7.7.1.0 ; commande=list ; code=" +
            (duplicate ? "0x00000000 (0) ; recherches=2 ; entrées=2" : "0x8A150014 ; recherches=3 ; entrées=0"), result.TechnicalDetails);
        if (duplicate) Assert.Contains(second, result.TechnicalDetails);
        Assert.DoesNotContain(runner.Runs, request => request.Arguments[0] == "upgrade");
        AssertSafe(runner);
    }

    [Fact]
    public async Task T6_T7_Fallback_filters_identity_and_source_after_spinner()
    {
        var table = Table(Package with { Id = "microsoft.powershell" }, true) + "\n" +
            Row("Preview", "Microsoft.PowerShell.Preview", "1.0", "winget") + "\n" +
            Row("Store", Package.Id, "2.0", "msstore");
        var (_, runner) = await Execute(list: query => query == "--id" ? Run(0, " \r   - \r   \\ \r\r" + EmptyFr + "\r\n ") : Run(0, table));
        Assert.Contains(runner.Runs, request => request.Arguments[0] == "upgrade");
        Assert.DoesNotContain(runner.Runs, request => request.Arguments.Contains("--name"));
        AssertSafe(runner);
    }

    [Fact]
    public async Task T8_Exact_match_preserves_not_found_diagnostic()
    {
        var (result, runner) = await Execute(Run(NotFound));
        Assert.Contains("paquet introuvable dans cette source (code 0x8A150014)", result.Message);
        Assert.DoesNotContain("WinGet ne retrouve pas l’installation actuelle", result.Message);
        Assert.All(runner.Runs.Where(request => request.Arguments[0] == "list"),
            request => Assert.Equal("--id", request.Arguments[1]));
        AssertSafe(runner);
    }

    [Theory]
    [InlineData(unchecked((int)0x8A15008E), "Une version plus récente a été trouvée, mais la technologie d’installation est différente de la version actuelle installée. Désinstallez le package et installez la version la plus récente.")]
    [InlineData(0, "1 mises à niveau du ou des packages sont bloquées, car les versions plus récentes utilisent une technologie d'installation différente de celle de l'installation actuelle. Désinstallez chaque package, puis installez la nouvelle version.")]
    [InlineData(unchecked((int)0x8A15008E), "A newer version was found, but the install technology is different from the current version installed. Please uninstall the package and install the newer version.")]
    public async Task T9_Installation_technology(int code, string output)
    {
        var (result, runner) = await Execute(Run(code, output));
        Assert.Equal("en erreur", result.VerifiedStatus);
        Assert.Contains(WingetFailureText.TechnologyMessage(Package), result.Message);
        Assert.Contains("https://learn.microsoft.com/powershell/", result.Message);
        Assert.Contains($"commande=upgrade ; code=0x{code:X8}", result.TechnicalDetails);
        Assert.Contains(WingetFailureText.Normalize(output)[..Math.Min(output.Length, 200)], result.TechnicalDetails);
        AssertSafe(runner);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task T10_Access_denied_depends_on_installer(bool msix, bool powerShell)
    {
        var app = powerShell ? Package : Package with { Id = "Vendor.Tool", Name = "Outil" };
        var output = msix
            ? "Téléchargement en cours https://github.com/PowerShell/PowerShell/releases/download/v7.7.1/PowerShell-7.7.1.msixbundle\nÉchec du programme d’installation avec le code de sortie : 0x80070005 : Access is denied."
            : "Installer failed with exit code: 0x80070005 : Access is denied.";
        var (result, runner) = await Execute(Run(msix ? unchecked((int)0x80070005) : 1, output), app: app);
        Assert.Equal("en erreur", result.VerifiedStatus);
        Assert.False(result.WasUnavailable);
        Assert.Contains(WingetFailureText.AccessDeniedMessage(app, msix), result.Message);
        Assert.DoesNotContain("Catalogue", result.Message);
        Assert.Equal(!msix && powerShell, result.Message.Contains("https://learn.microsoft.com/powershell/"));
        AssertSafe(runner);
    }

    [Theory]
    [InlineData(true, unchecked((int)0x8A150010), "Aucun programme d’installation applicable n’a été trouvé.")]
    [InlineData(false, 1, "No applicable installer found; see logs for more details.")]
    public async Task T11_No_applicable_installer(bool powerShell, int code, string output)
    {
        var app = powerShell ? Package : Package with { Id = "Vendor.Tool", Name = "Outil" };
        var (result, runner) = await Execute(Run(code, output), app: app);
        Assert.Contains(WingetFailureText.NoInstallerMessage(app, code), result.Message);
        Assert.DoesNotContain("https://learn.microsoft.com/powershell/", result.Message);
        AssertSafe(runner);
    }

    [Theory]
    [InlineData(3010, "3010")]
    [InlineData(1641, "1641")]
    [InlineData(unchecked((int)0x8A150109), "0x8A150109")]
    [InlineData(unchecked((int)0x8A15010B), "0x8A15010B")]
    [InlineData(unchecked((int)0x8A15010A), "0x8A15010A")]
    public async Task T12_Reboot_required(int code, string codeText)
    {
        var (result, runner) = await Execute(Run(code));
        Assert.False(result.Succeeded);
        Assert.True(result.RebootRequired);
        Assert.Equal("redémarrage nécessaire", result.VerifiedStatus);
        Assert.Contains(code == unchecked((int)0x8A15010A)
            ? "Installation impossible avant un redémarrage (code 0x8A15010A). Redémarrez le PC, puis relancez Tout mettre à jour."
            : $"Redémarrage nécessaire pour terminer l’installation (code {codeText}). Redémarrez le PC, puis relancez Tout mettre à jour pour vérifier.", result.Message);
        AssertSafe(runner);
    }

    [Theory]
    [InlineData(1618, "", "1618")]
    [InlineData(unchecked((int)0x8A150102), "", "0x8A150102")]
    [InlineData(1, "Une autre installation est déjà en cours. Veuillez réessayez.", "1")]
    public async Task T13_Installation_already_running(int code, string output, string codeText)
    {
        var (result, runner) = await Execute(Run(code, output));
        Assert.Contains($"Une autre installation est en cours (code {codeText}). Attendez qu’elle se termine, puis relancez Tout mettre à jour.", result.Message);
        AssertSafe(runner);
    }

    [Theory]
    [InlineData("Échec de la tentative de mise à jour de la source : winget")]
    [InlineData("Failed in attempting to update the source: winget")]
    public async Task T14_Source_failure_is_visible_before_upgrade(string output)
    {
        var (result, runner) = await Execute(source: Run(0, output));
        Assert.False(result.Succeeded);
        Assert.True(result.WasUnavailable);
        Assert.Equal(WingetFailureText.CatalogMessage, result.Message);
        Assert.Equal("Id=Microsoft.PowerShell ; source=winget ; version demandée=7.7.1.0 ; commande=source update ; code=0x00000000 (0)\n" + output, result.TechnicalDetails);
        Assert.Equal(2, runner.Runs.Count);
        AssertSafe(runner);

        (result, runner) = await Execute(Run(0, "Failed when searching source: winget"));
        Assert.True(result.WasUnavailable);
        Assert.Equal("indisponible", result.VerifiedStatus);
        Assert.EndsWith(". " + WingetFailureText.CatalogMessage, result.Message);
        AssertSafe(runner);
    }

    [Fact]
    public async Task T15_List_source_error_does_not_launch_upgrade()
    {
        var (result, runner) = await Execute(list: _ => Run(0, "Échec lors de la recherche de la source : winget"));
        Assert.True(result.WasUnavailable);
        Assert.Equal("indisponible", result.VerifiedStatus);
        Assert.Equal(Key + WingetFailureText.CatalogMessage, result.Message);
        Assert.DoesNotContain(runner.Runs, request => request.Arguments[0] == "upgrade");
        AssertSafe(runner);
    }

    [Theory]
    [InlineData("Échec de la tentative de mise à jour de la source : winget\n ")]
    [InlineData("Failed when searching source: winget")]
    public async Task T16_Scan_reports_unavailable_catalog(string output)
    {
        var calls = new Queue<string>(["v1.30.0", "VIRGIL_MODULE_MISSING", output]);
        var runner = new Runner(_ => Run(0, calls.Dequeue()));
        var scan = new WingetUpdateScanService(new(runner, ["winget.exe"]), runner, new(), new(new EmptyPendingRebootProbe()), new(runner));
        var report = await scan.ScanAsync(UpdateScanRequest.DeepPreview with { IncludeDriverInventory = false }, null, default);
        Assert.Empty(report.Items);
        Assert.Contains(WingetFailureText.CatalogMessage, report.Errors);
    }

    [Fact]
    public async Task T17_Excerpt_keeps_last_twenty_useful_lines()
    {
        var lines = Enumerable.Range(1, 30).Select(i => i == 16 ? "a | b" : $"ligne {i:D2}").ToArray();
        var (result, runner) = await Execute(Run(1, string.Join("\r-\r\\\r██████ 1,2 Mo\r", lines)));
        lines[15] = "a   b";
        Assert.Equal(lines.Skip(10), result.TechnicalDetails!.Split('\n').Skip(1));
        AssertSafe(runner);
    }

    private static void AssertSafe(Runner runner)
    {
        Assert.All(runner.Runs, request =>
        {
            Assert.DoesNotContain(request.Arguments, argument => argument is "--force" or "--all" or "--include-unknown"
                or "--include-pinned" or "--installer-type" or "uninstall" or "reset");
            if (request.Arguments[0] == "list") Assert.Equal(TimeSpan.FromSeconds(60), request.Timeout);
            if (request.Arguments[0] is "list" or "upgrade" or "show")
            {
                Assert.Contains("--accept-source-agreements", request.Arguments);
                Assert.Contains("--disable-interactivity", request.Arguments);
            }
            if (request.Arguments[0] == "source")
            {
                Assert.Contains("--disable-interactivity", request.Arguments);
                Assert.DoesNotContain("--accept-source-agreements", request.Arguments);
            }
        });
    }
}
