using Virgil.Contracts.LocalAi;
using Virgil.Infrastructure.LocalAi;
using Virgil.Infrastructure.Storage;
using Xunit;

namespace Virgil.Tests;

public sealed class JsonLocalAiSettingsStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "VirgilTests", Guid.NewGuid().ToString("N"));
    private VirgilPaths Paths => new(Path.Combine(_root, "local"), Path.Combine(_root, "roaming"));
    private string SettingsDirectory => Path.GetDirectoryName(Paths.SettingsFile)!;
    private string SettingsFile => Path.Combine(SettingsDirectory, "local-ai.json");

    [Fact]
    public void MissingFileUsesDefaultsWithoutCreatingAnything()
    {
        var warnings = new List<string>();
        var store = new JsonLocalAiSettingsStore(Paths, warnings.Add);

        Assert.Equal(new LocalAiSettings(), store.Current);
        Assert.Empty(warnings);
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task SaveUpdatesCurrentAndReloadsAllSettings()
    {
        var store = new JsonLocalAiSettingsStore(Paths);
        var settings = new LocalAiSettings
        {
            Enabled = true,
            ModelFolder = Path.Combine(_root, "custom"),
            AllowNetwork = true,
            SchemaVersion = 2
        };

        await store.SaveAsync(settings, CancellationToken.None);

        Assert.Equal(settings, store.Current);
        Assert.Equal(settings, new JsonLocalAiSettingsStore(Paths).Current);
        Assert.Equal(SettingsFile, Assert.Single(Directory.GetFiles(SettingsDirectory)));
        Assert.False(File.Exists(Paths.SettingsFile));
    }

    [Fact]
    public async Task DefaultAndCustomModelFoldersAreResolvedWithoutCreatingThem()
    {
        var store = new JsonLocalAiSettingsStore(Paths);
        var defaultFolder = Path.Combine(_root, "local", "Virgil", "ia");
        var customFolder = Path.Combine(_root, "custom");

        Assert.Equal(defaultFolder, store.DefaultModelFolder);
        Assert.Equal(defaultFolder, store.EffectiveModelFolder);

        await store.SaveAsync(new LocalAiSettings { ModelFolder = "" }, CancellationToken.None);
        Assert.Equal(defaultFolder, store.EffectiveModelFolder);

        await store.SaveAsync(new LocalAiSettings { ModelFolder = customFolder }, CancellationToken.None);
        Assert.Equal(customFolder, store.EffectiveModelFolder);
        Assert.Equal(customFolder, new JsonLocalAiSettingsStore(Paths).EffectiveModelFolder);
        Assert.False(Directory.Exists(defaultFolder));
        Assert.False(Directory.Exists(customFolder));
    }

    [Theory]
    [InlineData("{private-invalid-json")]
    [InlineData("null")]
    public void InvalidJsonFallsBackAndWarnsOnceWithoutDisclosingContent(string json)
    {
        Paths.EnsureSettingsDirectory();
        File.WriteAllText(SettingsFile, json);
        var warnings = new List<string>();

        var store = new JsonLocalAiSettingsStore(Paths, warnings.Add);

        Assert.Equal(new LocalAiSettings(), store.Current);
        var warning = Assert.Single(warnings);
        Assert.DoesNotContain(json, warning);
        Assert.DoesNotContain("JsonException", warning);
        Assert.Equal(json, File.ReadAllText(SettingsFile));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
