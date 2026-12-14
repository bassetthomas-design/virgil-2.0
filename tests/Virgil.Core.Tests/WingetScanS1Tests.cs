using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Xunit;

namespace Virgil.Tests;

public sealed class WingetScanS1Tests
{
    private const string Header = "Name         Id                   Version   Available Source";
    private const string Separator = "-------------------------------------------------------------";
    private const string Vlc = "VLC          VideoLAN.VLC         3.0.18    3.0.20    winget";
    private const string Warning = "Une ligne du tableau WinGet a été ignorée (format inattendu). Les autres mises à jour restent listées.";

    [Fact]
    public async Task Empty_module_inventory_still_runs_cli_upgrade_without_include_unknown()
    {
        var runner = new ScanRunner();
        var service = new WingetUpdateScanService(new WingetAvailabilityService(runner, ["winget.exe"]), runner,
            new UpdateRiskClassifier(), new WindowsUpdateStatusService(new EmptyPendingRebootProbe()), new DriverInformationService(runner));

        var report = await service.ScanAsync(new UpdateScanRequest
        {
            IncludeApplicationUpdates = true,
            IncludeDriverInventory = false
        }, null, CancellationToken.None);

        var item = Assert.Single(report.Items);
        AssertText("VideoLAN.VLC", item.Id);
        AssertText("3.0.18", item.InstalledVersion);
        AssertText("3.0.20", item.AvailableVersion);
        Assert.Equal(UpdateSource.Winget, item.Source);
        Assert.Contains(runner.Requests, request =>
            request.Arguments.Contains("upgrade") && !request.Arguments.Contains("--include-unknown"));
        Assert.All(runner.Requests, request =>
        {
            Assert.DoesNotContain("Install-Module".ReplaceLineEndings("\n"), string.Join(" ", request.Arguments).ReplaceLineEndings("\n"));
            Assert.DoesNotContain("--all", request.Arguments);
        });
    }

    [Fact]
    public async Task Empty_module_and_explicit_empty_cli_result_report_no_application_updates()
    {
        var runner = new ScanRunner { IncludeVlc = false };
        var service = new WingetUpdateScanService(new WingetAvailabilityService(runner, ["winget.exe"]), runner,
            new UpdateRiskClassifier(), new WindowsUpdateStatusService(new EmptyPendingRebootProbe()), new DriverInformationService(runner));

        var report = await service.ScanAsync(new UpdateScanRequest
        {
            IncludeApplicationUpdates = true,
            IncludeDriverInventory = false
        }, null, CancellationToken.None);

        Assert.Empty(report.Items);
        Assert.Empty(report.Errors);
        AssertText("Aucune mise à jour applicative détectée", report.OverallStatus);
        Assert.Contains(runner.Requests, request =>
            request.Arguments.Contains("upgrade") && !request.Arguments.Contains("--include-unknown"));
        Assert.All(runner.Requests, request =>
        {
            Assert.DoesNotContain("Install-Module".ReplaceLineEndings("\n"), string.Join(" ", request.Arguments).ReplaceLineEndings("\n"));
            Assert.DoesNotContain("--all", request.Arguments);
        });
    }

    [Fact]
    public void Parser_skips_an_invalid_long_row_keeps_the_following_package_and_warns_once()
    {
        string[] lines =
        [
            Header,
            Separator,
            Vlc,
            "Invalid      Invalid Id           1.0       2.0       winget",
            "Invalid      Another Invalid      1.0       2.0       winget",
            "PowerToys    Microsoft.PowerToys  0.80      0.81      winget",
            "1 upgrade available."
        ];

        var result = WingetUpgradeParser.Parse(string.Join("\n", lines));

        Assert.Collection(result.Items,
            item => AssertText("VideoLAN.VLC", item.Id),
            item => AssertText("Microsoft.PowerToys", item.Id));
        AssertText(Warning, Assert.Single(result.Warnings));
    }

    [Theory]
    [InlineData("winget-fr.txt", 2)]
    [InlineData("winget-en.txt", 1)]
    [InlineData("winget-multi.txt", 3)]
    public void Existing_fixtures_still_parse_without_warnings(string fixture, int count)
    {
        var path = Path.Combine(TestRepositoryRoot.FindRepositoryRoot(), "tests", "Virgil.Core.Tests", "Fixtures", fixture);
        var result = WingetUpgradeParser.Parse(File.ReadAllText(path).ReplaceLineEndings("\n"));

        Assert.Equal(count, result.Items.Count);
        Assert.Empty(result.Warnings);
        if (string.Equals(fixture, "winget-fr.txt", StringComparison.Ordinal))
        {
            AssertText("Ubisoft.Connect", result.Items[0].Id);
            AssertText("< 174.2.0.13389", result.Items[0].InstalledVersion);
            AssertText("174.2.0.13389", result.Items[0].AvailableVersion);
            Assert.True(result.Items[0].IsInstalledVersionUnknown);
            AssertText("Discord.Discord", result.Items[1].Id);
            AssertText("1.0.9262", result.Items[1].InstalledVersion);
            AssertText("1.0.9264", result.Items[1].AvailableVersion);
            Assert.True(result.Items[1].RequiresExplicitTarget);
        }
    }

    [Fact]
    public void Whitespace_line_still_closes_the_current_table_before_prose()
    {
        string[] lines =
        [
            Header,
            Separator,
            Vlc,
            new string(' ', Header.Length),
            "This summary is long enough to reach the final column of the table."
        ];

        var result = WingetUpgradeParser.Parse(string.Join("\n", lines));

        AssertText("VideoLAN.VLC", Assert.Single(result.Items).Id);
        Assert.Empty(result.Warnings);
    }

    private static void AssertText(string expected, string actual) =>
        Assert.Equal(expected.ReplaceLineEndings("\n"), actual.ReplaceLineEndings("\n"));

    private sealed class ScanRunner : IProcessRunner
    {
        public bool IncludeVlc { get; init; } = true;
        public List<ProcessRunRequest> Requests { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            string[] lines = IncludeVlc ? [Header, Separator, Vlc] : ["No applicable upgrade found."];
            var output = request.FileName == "powershell.exe" ? "[]"
                : request.Arguments.Contains("--version") ? "1.8.0"
                : request.Arguments.Contains("upgrade") ? string.Join("\n", lines)
                : throw new InvalidOperationException("Requête inattendue dans le scan WinGet simulé.");
            return Task.FromResult(new ProcessRunResult(0, output, string.Empty));
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
