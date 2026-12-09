using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Virgil.Core.Interventions;

namespace Virgil.Infrastructure.Windows;

public sealed class WindowsSystemCleanupService(IInterventionElevatedHelperClient helper, Func<long?>? freeSpace = null)
    : ISystemCleanupService
{
    public async Task<SystemCleanupResult> RunAsync(CleanupZoneId zone, CancellationToken cancellationToken)
    {
        var (id, title) = zone switch
        {
            CleanupZoneId.WindowsUpdateCache => (InterventionId.CleanWindowsUpdateCache, "Vider le cache Windows Update"),
            CleanupZoneId.DeliveryOptimizationCache => (InterventionId.CleanDeliveryOptimizationCache, "Vider le cache Delivery Optimization"),
            CleanupZoneId.WindowsComponentStore => (InterventionId.CleanComponentStore, "Nettoyer les anciennes mises à jour Windows"),
            _ => throw new ArgumentOutOfRangeException(nameof(zone))
        };
        var before = ReadFreeSpace();
        try
        {
            var response = await helper.ExecuteAsync(new InterventionDefinition
            {
                Id = id,
                Title = title,
                RequiresAdministrator = true,
                RiskLevel = InterventionRiskLevel.Sensitive
            }, cancellationToken).ConfigureAwait(false);
            var after = ReadFreeSpace();
            const string prefix = "VIRGIL|cleanup|ERROR|";
            var errors = response.SummaryOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Where(line => line.StartsWith(prefix, StringComparison.Ordinal)).Select(line => line[prefix.Length..]).ToArray();

            return response.Status switch
            {
                InterventionStatus.Completed or InterventionStatus.RebootRequired => new(CleanupStepStatus.Completed, before, after, errors),
                InterventionStatus.Cancelled => new(CleanupStepStatus.Cancelled, before, after, [.. errors, "Nettoyage annulé."]),
                InterventionStatus.PartialFailure when response.ExitCode == 2 => new(CleanupStepStatus.Failed, before, after, errors),
                InterventionStatus.PartialFailure => new(CleanupStepStatus.PartialFailure, before, after,
                    errors.Length > 0 ? errors : [PartialError(zone, response.ExitCode)]),
                _ => new(CleanupStepStatus.Failed, before, after, [string.IsNullOrWhiteSpace(response.ReadableError)
                    ? "Droits administrateur refusés ou assistant indisponible : aucune suppression." : response.ReadableError])
            };
        }
        catch (OperationCanceledException)
        {
            return new(CleanupStepStatus.Cancelled, before, ReadFreeSpace(), ["Nettoyage annulé."]);
        }
        catch (Exception ex)
        {
            return new(CleanupStepStatus.Failed, before, ReadFreeSpace(), [$"Nettoyage Windows impossible : {ex.Message}"]);
        }
    }

    private long? ReadFreeSpace()
    {
        try
        {
            return freeSpace is not null ? freeSpace() :
                new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string PartialError(CleanupZoneId zone, int code) => zone switch
    {
        CleanupZoneId.WindowsUpdateCache => $"Cache Windows Update : nettoyage incomplet (code {code}).",
        CleanupZoneId.DeliveryOptimizationCache => $"Échec du vidage du cache Delivery Optimization : l'outil Windows a renvoyé le code {code}.",
        _ => $"Anciennes mises à jour Windows : DISM a renvoyé le code {code}. Redémarrez le PC puis relancez le nettoyage."
    };
}
