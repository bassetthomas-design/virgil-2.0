namespace Virgil.Contracts;

public static class WindowsUpdateTarget
{
    public static string Kind(bool driver, bool feature, bool optional) =>
        feature ? "feature" : (optional ? "optional-" : "") + (driver ? "driver" : "software");

    public static bool Valid(string token)
    {
        var parts = token.Split(':');
        return parts.Length == 3 && parts[0] is "software" or "optional-software" or "driver" or "optional-driver" or "feature"
            && parts[1].Length == 36 && Guid.TryParseExact(parts[1], "D", out _)
            && parts[2].All(char.IsAsciiDigit) && int.TryParse(parts[2], out var revision) && revision >= 0;
    }
}

public sealed record DriverUpdateOutcome(string Identity, string Title, string Status, string Message, bool RebootRequired = false);

public enum UpdateScanScope
{
    AvailabilityOnly,
    DeepPreview
}

public enum UpdateSource
{
    Winget,
    MicrosoftStore,
    WindowsUpdate,
    Driver,
    FirmwareInformation
}

public enum UpdateRiskLevel
{
    Safe,
    ValidationRequired,
    Sensitive,
    CriticalInformationOnly
}

public enum UpdateItemStatus
{
    Available,
    Completed,
    Skipped,
    Failed,
    Cancelled,
    InformationOnly
}

public sealed record UpdateScanRequest
{
    public static UpdateScanRequest QuickAvailability { get; } = new()
    {
        Scope = UpdateScanScope.AvailabilityOnly,
        IncludeApplicationUpdates = false,
        IncludeDriverInventory = false
    };

    public static UpdateScanRequest DeepPreview { get; } = new()
    {
        Scope = UpdateScanScope.DeepPreview,
        IncludeApplicationUpdates = true,
        IncludeDriverInventory = true
    };

    public UpdateScanScope Scope { get; init; }

    public bool IncludeApplicationUpdates { get; init; }

    public bool IncludeDriverInventory { get; init; }
}

public sealed record WingetAvailability
{
    public bool IsAvailable { get; init; }

    public string? ExecutablePath { get; init; }

    public string? Version { get; init; }

    public string Message { get; init; } = "WinGet non détecté.";

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    public static WingetAvailability Unavailable(string message, IReadOnlyList<string>? errors = null)
    {
        return new WingetAvailability
        {
            IsAvailable = false,
            Message = message,
            Errors = errors ?? Array.Empty<string>()
        };
    }
}

public sealed record WingetCapabilities
{
    public bool SupportsAcceptSourceAgreements { get; init; }

    public bool SupportsAcceptPackageAgreements { get; init; }

    public bool SupportsDisableInteractivity { get; init; }

    public bool SupportsIncludeUnknown { get; init; }

    public bool SupportsIncludePinned { get; init; }

    public static WingetCapabilities Conservative { get; } = new()
    {
        SupportsAcceptSourceAgreements = false,
        SupportsAcceptPackageAgreements = false,
        SupportsDisableInteractivity = false
    };
}

public sealed record UpdateCommandPreview
{
    public string ExecutablePath { get; init; } = string.Empty;

    public IReadOnlyList<string> Arguments { get; init; } = Array.Empty<string>();
}

public sealed record UpdateItem
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Publisher { get; init; } = string.Empty;

    public string InstalledVersion { get; init; } = string.Empty;

    public string AvailableVersion { get; init; } = string.Empty;

    public bool IsInstalledVersionUnknown { get; init; }

    public bool RequiresExplicitTarget { get; init; }

    public bool IsIdTruncated { get; init; }

    public UpdateSource Source { get; init; }

    public string SourceName { get; init; } = string.Empty;

    public string Scope { get; init; } = "Inconnu";

    public UpdateRiskLevel RiskLevel { get; init; } = UpdateRiskLevel.ValidationRequired;

    public string RiskReason { get; init; } = "Validation utilisateur requise.";

    public bool RequiresExplicitConfirmation { get; init; } = true;

    public UpdateItemStatus Status { get; init; } = UpdateItemStatus.Available;

    public UpdateCommandPreview? CommandPreview { get; init; }

    public string? Message { get; init; }

    public string? TechnicalDetails { get; init; }
}

public sealed record WindowsUpdateInformation
{
    public string Status { get; init; } = "À examiner dans Windows Update.";

    public string AvailabilityState { get; init; } = "inconnu";

    public int AvailableCount { get; init; }

    public string? UnavailableReason { get; init; }

    public string SettingsUri { get; init; } = "ms-settings:windowsupdate";

    public bool ServiceRegistryKeyPresent { get; init; }

    public bool PendingRebootDetected { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

public sealed record DriverInformation
{
    public string PublishedName { get; init; } = string.Empty;

    public string Provider { get; init; } = string.Empty;

    public string ClassName { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string Date { get; init; } = string.Empty;

    public string Signer { get; init; } = string.Empty;

    private string _status = FrenchDisplayLabels.Inventoried;

    public string Status
    {
        get => _status;
        init => _status = FrenchDisplayLabels.NormalizeLegacy(value);
    }
}

public sealed record DriverInventoryReport
{
    public bool WasAnalyzed { get; init; }

    public IReadOnlyList<DriverInformation> Drivers { get; init; } = Array.Empty<DriverInformation>();

    public IReadOnlyList<string> Recommendations { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

public sealed record UpdateScanReport
{
    public DateTimeOffset CapturedAt { get; init; } = DateTimeOffset.Now;

    public UpdateScanScope Scope { get; init; } = UpdateScanScope.AvailabilityOnly;

    public TimeSpan Duration { get; init; }

    private string _overallStatus = FrenchDisplayLabels.NotAnalyzed;

    public string OverallStatus
    {
        get => _overallStatus;
        init => _overallStatus = FrenchDisplayLabels.NormalizeLegacy(value);
    }

    public WingetAvailability Winget { get; init; } =
        WingetAvailability.Unavailable("WinGet non détecté.");

    public IReadOnlyList<UpdateItem> Items { get; init; } = Array.Empty<UpdateItem>();

    public WindowsUpdateInformation WindowsUpdate { get; init; } = new();

    public DriverInventoryReport Drivers { get; init; } = new();

    public IReadOnlyList<string> Recommendations { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    public bool IsWingetClientModuleMissing { get; init; }

    public int SafeCount => Items.Count(item => item.RiskLevel == UpdateRiskLevel.Safe);

    public int ValidationRequiredCount => Items.Count(item => item.RiskLevel == UpdateRiskLevel.ValidationRequired);

    public int SensitiveCount => Items.Count(item => item.RiskLevel == UpdateRiskLevel.Sensitive);

    public int InformationOnlyCount => Items.Count(item => item.RiskLevel == UpdateRiskLevel.CriticalInformationOnly);
}

public sealed record UpdateExecutionResult
{
    public UpdateItem Item { get; init; } = new();

    public UpdateItemStatus Status { get; init; }

    public string UserMessage { get; init; } = string.Empty;

    public string TechnicalDetails { get; init; } = string.Empty;

    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;

    public TimeSpan Duration { get; init; }
}

public sealed record UpdateSessionReport
{
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;

    public TimeSpan Duration { get; init; }

    public IReadOnlyList<UpdateExecutionResult> Results { get; init; } = Array.Empty<UpdateExecutionResult>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    public int CompletedCount => Results.Count(result => result.Status == UpdateItemStatus.Completed);

    public int SkippedCount => Results.Count(result => result.Status == UpdateItemStatus.Skipped);

    public int FailedCount => Results.Count(result => result.Status == UpdateItemStatus.Failed);

    public bool WasCancelled => Results.Any(result => result.Status == UpdateItemStatus.Cancelled) ||
        Errors.Any(error => error.Contains("annul", StringComparison.OrdinalIgnoreCase));
}

public sealed record UpdateScanSummary
{
    public bool WasAnalyzed { get; init; }

    public bool WingetAvailable { get; init; }

    public int ApplicationUpdates { get; init; }

    public int SensitiveUpdates { get; init; }

    public int DriverCount { get; init; }

    private string _status = FrenchDisplayLabels.NotAnalyzed;

    public string Status
    {
        get => _status;
        init => _status = FrenchDisplayLabels.NormalizeLegacy(value);
    }

    public IReadOnlyList<string> Recommendations { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    public static UpdateScanSummary NotAnalyzed { get; } = new();
}
