using Virgil.Core.Processes;
using Virgil.Core.Startup;
using Virgil.Infrastructure.Windows.Startup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC18StartupTests
{
    [Fact]
    public async Task Scheduled_task_json_lists_logon_tasks_read_only()
    {
        var runner = new Runner(new(0, """
            [{"Name":"NordVPN","Path":"\\","State":"Ready","Command":"nordvpn.exe"},
             {"Name":"Autre","Path":"\\","State":"Disabled","Command":null}]
            """, ""));
        var inventory = await Read(runner);
        Assert.Empty(inventory.Warnings);
        Assert.Collection(inventory.Items,
            item =>
            {
                Assert.Equal("NordVPN", item.Name);
                Assert.Equal("Activé", item.State);
                Assert.Equal("Tâche à l’ouverture de session", item.Source);
            },
            item =>
            {
                Assert.Equal("Désactivé", item.State);
                Assert.Equal("Commande indisponible", item.Path);
            });
        var request = Assert.Single(runner.Calls);
        Assert.Equal("powershell.exe", request.FileName);
        Assert.Equal(TimeSpan.FromSeconds(30), request.Timeout);
        Assert.Equal(new[] { "-NoProfile", "-NonInteractive", "-Command" }, request.Arguments.Take(3));
        Assert.Contains("Get-ScheduledTask | Where-Object", request.Arguments.Last());
        Assert.Contains("MSFT_TaskLogonTrigger", request.Arguments.Last());
        Assert.DoesNotContain("Register-ScheduledTask", request.Arguments.Last());
        Assert.DoesNotContain("Set-ScheduledTask", request.Arguments.Last());
    }

    [Fact]
    public async Task Scheduled_task_reader_failure_keeps_xml_and_warns()
    {
        var folder = Directory.CreateTempSubdirectory("Virgil-C18-Tasks-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Example"), """
                <Task><Triggers><LogonTrigger /></Triggers><Actions><Exec><Command>example.exe</Command></Exec></Actions></Task>
                """);
            var method = typeof(WindowsStartupInventorySource).GetMethod("ReadScheduledTasksAsync");
            Assert.NotNull(method);
            var result = await Assert.IsType<Task<StartupInventory>>(method.Invoke(null,
                [CreateReader(new Runner(new(1, "", "Accès refusé"))), folder.FullName, default(CancellationToken)]));
            Assert.Equal("Example", Assert.Single(result.Items).Name);
            Assert.Contains("Inventaire des tâches planifiées incomplet : accès limité.", result.Warnings);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Policies_run_keys_are_listed_without_approval_target()
    {
        var method = typeof(WindowsStartupInventorySource).GetMethod("ReadPolicyEntries");
        Assert.NotNull(method);
        var readHives = new List<StartupApprovalHive>();
        Func<StartupApprovalHive, IReadOnlyList<StartupRunValue>> reader = hive =>
        {
            readHives.Add(hive);
            return [new(hive.ToString(), "example.exe", null)];
        };
        var inventory = Assert.IsType<StartupInventory>(method.Invoke(null, [reader, default(CancellationToken)]));
        Assert.Equal(new[] { StartupApprovalHive.CurrentUser, StartupApprovalHive.LocalMachine }, readHives);
        Assert.Equal(2, inventory.Items.Count);
        Assert.All(inventory.Items, item =>
        {
            Assert.Null(item.ApprovalTarget);
            Assert.Equal("Clé Run (stratégie)", item.Source);
        });
    }

    // Resolve the new reader at runtime so the test-first commit can compile on the original base.
    private static object CreateReader(Runner runner)
    {
        var type = Assert.IsAssignableFrom<Type>(typeof(WindowsStartupInventorySource).Assembly
            .GetType("Virgil.Infrastructure.Windows.Startup.WindowsScheduledTaskReader"));
        return Activator.CreateInstance(type, runner)!;
    }

    private static Task<StartupInventory> Read(Runner runner)
    {
        var reader = CreateReader(runner);
        var method = reader.GetType().GetMethod("ReadAsync");
        Assert.NotNull(method);
        return Assert.IsType<Task<StartupInventory>>(method.Invoke(reader, [default(CancellationToken)]));
    }

    private sealed class Runner(ProcessRunResult result) : IProcessRunner
    {
        public List<ProcessRunRequest> Calls { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken token)
        {
            Calls.Add(request);
            return Task.FromResult(result);
        }

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken token) =>
            throw new InvalidOperationException("Lancement inattendu.");
    }
}
