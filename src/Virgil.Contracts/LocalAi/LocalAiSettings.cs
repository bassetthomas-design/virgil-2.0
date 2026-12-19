namespace Virgil.Contracts.LocalAi;

/// <summary>
/// Settings persisted for the local AI module.
/// </summary>
public sealed record LocalAiSettings
{
    /// <summary>Whether the local AI module is enabled.</summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Custom model directory. A null value selects the default directory.
    /// </summary>
    public string? ModelFolder { get; init; }

    /// <summary>
    /// Whether the module is allowed to use the network.
    /// </summary>
    public bool AllowNetwork { get; init; }

    /// <summary>Version of the persisted settings schema.</summary>
    public int SchemaVersion { get; init; } = 1;
}
