using System.Security;
using System.Text.Json;
using Virgil.Contracts.LocalAi;
using Virgil.Infrastructure.Storage;

namespace Virgil.Infrastructure.LocalAi;

/// <summary>
/// Stores the settings of the local AI module beside the application settings.
/// </summary>
public sealed class JsonLocalAiSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly VirgilPaths _paths;
    private readonly string _settingsFile;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public JsonLocalAiSettingsStore(VirgilPaths paths, Action<string>? warning = null)
    {
        _paths = paths;
        _settingsFile = Path.Combine(Path.GetDirectoryName(paths.SettingsFile)!, "local-ai.json");
        DefaultModelFolder = Path.Combine(Path.GetDirectoryName(paths.LogsDirectory)!, "ia");
        Current = new LocalAiSettings();

        try
        {
            Current = JsonSerializer.Deserialize<LocalAiSettings>(File.ReadAllText(_settingsFile), JsonOptions)
                ?? throw new JsonException();
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or SecurityException)
        {
            warning?.Invoke("Réglages du module IA local illisibles ou invalides. Les valeurs par défaut sont utilisées.");
        }
    }

    public LocalAiSettings Current { get; private set; }

    public string DefaultModelFolder { get; }

    public string EffectiveModelFolder =>
        Current.ModelFolder is { Length: > 0 } customFolder ? customFolder : DefaultModelFolder;

    public async Task SaveAsync(LocalAiSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var temporaryFile = $"{_settingsFile}.{Guid.NewGuid():N}.tmp";
        await _saveLock.WaitAsync(ct).ConfigureAwait(false);

        try
        {
            _paths.EnsureSettingsDirectory();
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            await File.WriteAllTextAsync(temporaryFile, json, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temporaryFile, _settingsFile, overwrite: true);
            Current = settings;
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryFile))
                {
                    File.Delete(temporaryFile);
                }
            }
            finally
            {
                _saveLock.Release();
            }
        }
    }
}
