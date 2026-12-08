using Virgil.Core.Processes;
using Virgil.Infrastructure.Windows.Startup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC19StartupTests
{
    [Fact]
    public async Task Boot_trigger_tasks_are_listed_with_their_own_source()
    {
        var runner = new Runner(new(0, """
            [{"Name":"Démarrage","State":"Ready","Trigger":"Boot"},
             {"Name":"Session","State":"Ready"}]
            """, ""));
        var inventory = await new WindowsScheduledTaskReader(runner).ReadAsync(default);

        Assert.Empty(inventory.Warnings);
        Assert.Collection(inventory.Items,
            task => Assert.Equal("Tâche au démarrage de Windows", task.Source),
            task => Assert.Equal("Tâche à l’ouverture de session", task.Source));
        var script = Assert.Single(runner.Requests).Arguments.Last();
        Assert.Contains("MSFT_TaskBootTrigger", script);
        Assert.Contains("MSFT_TaskLogonTrigger", script);
        foreach (var verb in new[] { "Register", "Unregister", "Set", "Enable", "Disable", "Start" })
            Assert.DoesNotContain(verb + "-ScheduledTask", script);
    }

    [Fact]
    public async Task Unsupported_trigger_is_skipped_with_one_warning()
    {
        var runner = new Runner(new(0, """
            [{"Name":"Midi","Trigger":"Time"},{"Name":"Minuit","Trigger":"Time"},{"Name":"Session","Trigger":"Logon"}]
            """, ""));
        var inventory = await new WindowsScheduledTaskReader(runner).ReadAsync(default);

        Assert.Equal("Session", Assert.Single(inventory.Items).Name);
        Assert.Equal("Une tâche planifiée a un déclencheur non pris en charge.", Assert.Single(inventory.Warnings));
    }

    [Fact]
    public async Task Xml_boot_trigger_is_listed_and_both_triggers_use_logon_source()
    {
        var folder = Directory.CreateTempSubdirectory("Virgil-C19-Tasks-");
        try
        {
            await WriteTask("Démarrage", "<BootTrigger />");
            await WriteTask("Mixte", "<BootTrigger /><LogonTrigger />");
            var reader = new WindowsScheduledTaskReader(new Runner(new(1, "", "Accès refusé")));
            var inventory = await WindowsStartupInventorySource.ReadScheduledTasksAsync(reader, folder.FullName, default);

            Assert.Equal(2, inventory.Items.Count);
            Assert.Equal("Tâche au démarrage de Windows",
                Assert.Single(inventory.Items, item => item.Name == "Démarrage").Source);
            Assert.Equal("Tâche à l’ouverture de session",
                Assert.Single(inventory.Items, item => item.Name == "Mixte").Source);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        Task WriteTask(string name, string triggers) =>
            File.WriteAllTextAsync(Path.Combine(folder.FullName, name), $"""
                <Task><Triggers>{triggers}</Triggers><Actions><Exec><Command>exemple.exe</Command></Exec></Actions></Task>
                """);
    }

    private sealed class Runner(ProcessRunResult result) : IProcessRunner
    {
        public List<ProcessRunRequest> Requests { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            Requests.Add(request);
            return Task.FromResult(result);
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Lancement inattendu.");
    }
}
