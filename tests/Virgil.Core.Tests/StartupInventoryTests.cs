using Virgil.Infrastructure.Windows.Startup;
using Xunit;

namespace Virgil.Core.Tests;

public sealed class StartupInventoryTests
{
    [Theory]
    [InlineData(2, "Activé")]
    [InlineData(6, "Activé")]
    [InlineData(3, "Désactivé")]
    [InlineData(7, "Désactivé")]
    [InlineData(99, "État inconnu")]
    public void Approval_state_distinguishes_enabled_disabled_and_unknown(byte state, string expected)
    {
        var value = new byte[12];
        value[0] = state;
        Assert.Equal(expected, WindowsStartupInventorySource.State(value));
    }
    [Fact]
    public void Missing_or_truncated_approval_is_not_reported_enabled()
    {
        Assert.Equal("État inconnu", WindowsStartupInventorySource.State(null));
        Assert.Equal("État inconnu", WindowsStartupInventorySource.State(new byte[] { 2 }));
    }

    [Theory]
    [InlineData(0, true, "Désactivé")]
    [InlineData(1, true, "Désactivé")]
    [InlineData(2, false, "Activé")]
    [InlineData(3, true, "Désactivé (stratégie)")]
    [InlineData(4, false, "Activé (stratégie)")]
    [InlineData(null, true, "Activé")]
    [InlineData(null, false, "Désactivé")]
    [InlineData(null, null, "État inconnu")]
    [InlineData(99, true, "État inconnu")]
    public void Packaged_startup_state_maps_registry_then_manifest(int? registry, bool? manifest, string expected)
    {
        Assert.Equal(expected, ReaderType().GetMethod("State")!.Invoke(null, [registry, manifest]));
    }

    [Fact]
    public void Packaged_startup_json_lists_six_store_apps_read_only()
    {
        const string json = """
            {"Items":[
                {"Name":"ChatGPT","State":2,"Publisher":"OpenAI","Path":"ChatGPT.exe","TaskId":"ChatGPT"},
                {"Name":"ChatGPT Classic","State":1,"TaskId":"Classic"},
                {"Name":"Intel Graphics Command Center","Enabled":false,"TaskId":"Intel"},
                {"Name":"LocalSend","State":1,"TaskId":"LocalSend"},
                {"Name":"Terminal","Enabled":false,"TaskId":"Terminal"},
                {"Name":"WhatsApp","State":1,"TaskId":"WhatsApp"}
            ],"Errors":0}
            """;
        var parsed = Assert.IsType<Virgil.Core.Startup.StartupInventory>(ReaderType().GetMethod("Parse")!.Invoke(null, [json]));
        Assert.Empty(parsed.Warnings);
        Assert.Equal(new[] { "ChatGPT", "ChatGPT Classic", "Intel Graphics Command Center", "LocalSend", "Terminal", "WhatsApp" },
            parsed.Items.Select(item => item.Name));
        Assert.Equal("Activé", parsed.Items[0].State);
        Assert.Equal("OpenAI", parsed.Items[0].Publisher);
        Assert.All(parsed.Items.Skip(1), item => Assert.Equal("Désactivé", item.State));
        Assert.All(parsed.Items, item =>
        {
            Assert.Null(item.ApprovalTarget);
            Assert.Equal("Compte actuel · Appli Microsoft Store", item.Source);
            Assert.Equal("Non vérifiée", item.Signature);
        });
    }

    [Fact, Trait("Category", "Windows")]
    public async Task Packaged_reader_failure_keeps_other_sources_and_warns()
    {
        var readerInterface = ReaderType().Assembly.GetType("Virgil.Infrastructure.Windows.Startup.IPackagedStartupReader", throwOnError: true)!;
        var failingReader = System.Reflection.DispatchProxy.Create(readerInterface, typeof(FailingReader));
        var constructor = typeof(WindowsStartupInventorySource).GetConstructor([readerInterface]);
        Assert.NotNull(constructor);
        var source = Assert.IsType<WindowsStartupInventorySource>(constructor.Invoke([failingReader]));
        var inventory = await source.ReadAsync(default);
        Assert.Contains("Applis du Microsoft Store au démarrage : lecture impossible.", inventory.Warnings);
    }

    private static Type ReaderType() => typeof(WindowsStartupInventorySource).Assembly.GetType(
        "Virgil.Infrastructure.Windows.Startup.WindowsPackagedStartupReader", throwOnError: true)!;

    public class FailingReader : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException("Lecture indisponible.");
    }
}
