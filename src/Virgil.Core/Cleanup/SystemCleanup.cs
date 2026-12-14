using Virgil.Contracts;

namespace Virgil.Core.Cleanup;

public interface ISystemCleanupService
{
    Task<SystemCleanupResult> RunAsync(CleanupZoneId zone, CancellationToken cancellationToken);
}

public sealed record SystemCleanupResult(CleanupStepStatus Status, long? FreeBytesBefore, long? FreeBytesAfter,
    IReadOnlyList<string> Errors, int? DeletedFiles = null, long? DeletedBytes = null);

public static class SystemCleanupZones
{
    public static bool Handles(CleanupZoneId id) =>
        id is CleanupZoneId.WindowsUpdateCache or CleanupZoneId.DeliveryOptimizationCache or CleanupZoneId.WindowsComponentStore or CleanupZoneId.WindowsOld;
}
