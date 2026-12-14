using Virgil.Contracts;
using Virgil.Core.Processes;
using Virgil.Core.Updates;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class D1bisADisplayLabelsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backend_formats_its_own_labels_without_rewriting_application_names(bool sourceFails)
    {
        var runner = new Runner(sourceFails);
        var backend = new WindowsUpdateSequenceBackend(runner, null!, null!, () => "helper", new WingetAvailabilityService(runner, ["winget.exe"]));
        var app = new UpdateItem { Id = "vendor.tool", Name = "WinGetUI", SourceName = "winget", InstalledVersion = "5.0", AvailableVersion = "6.0" };
        var result = await backend.ExecuteAsync(new(app.Id, app.Name, UpdateComponent.Winget, app), CancellationToken.None);
        Assert.Equal(!sourceFails, result.Succeeded);
        Assert.Equal(sourceFails, result.WasUnavailable);
        Assert.Equal("WinGetUI", result.Step.Title);
        Assert.Equal("WinGetUI", result.Step.Application!.Name);
        Assert.Equal(sourceFails ? 0 : 1, runner.Upgrades);
        if (!sourceFails)
        {
            Assert.Contains("Application mise à jour : WinGetUI.", result.Message);
            Assert.Contains("winget/vendor.tool", result.Message);
            Assert.Contains("5.0 → 6.0", result.Message);
        }
        else Assert.Contains("WinGet : erreur", result.Message);
    }

    private sealed class Runner(bool sourceFails) : IProcessRunner
    {
        public int Upgrades { get; private set; }
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            if (request.Arguments[0] == "upgrade") Upgrades++;
            return Task.FromResult(new ProcessRunResult(sourceFails && request.Arguments[0] == "source" ? 1 : 0,
                request.Arguments[0] == "--version" ? "1.8.0" : request.Arguments[0] == "list" ? $"Name Id          Version\n------------------------\nApp  vendor.tool {5 + Upgrades}.0" : "", ""));
        }
        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) => throw new InvalidOperationException();
    }
}
