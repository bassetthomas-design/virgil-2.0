using System.Globalization;
using Virgil.Contracts;
using Virgil.Core.Cleanup;
using Virgil.Core.Interventions;

namespace Virgil.Infrastructure.Windows;

public sealed class WindowsSystemCleanupService(IInterventionElevatedHelperClient helper, Func<long?>? freeSpace = null,
    Func<bool>? windowsOldExists = null)
    : ISystemCleanupService
{
    public async Task<SystemCleanupResult> RunAsync(CleanupZoneId zone, CancellationToken cancellationToken)
    {
        var (id, title) = zone switch
        {
            CleanupZoneId.WindowsUpdateCache => (InterventionId.CleanWindowsUpdateCache, "Vider le cache Windows Update"),
            CleanupZoneId.DeliveryOptimizationCache => (InterventionId.CleanDeliveryOptimizationCache, "Vider le cache Delivery Optimization"),
            CleanupZoneId.WindowsComponentStore => (InterventionId.CleanComponentStore, "Nettoyer les anciennes mises à jour Windows"),
            CleanupZoneId.WindowsOld => (InterventionId.CleanWindowsOld, "Supprimer l'ancienne installation Windows (Windows.old)"),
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
            var lines = response.SummaryOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var errors = lines
                .Where(line => line.StartsWith(prefix, StringComparison.Ordinal)).Select(line => line[prefix.Length..]).ToArray();

            SystemCleanupResult result = response.Status switch
            {
                InterventionStatus.Completed or InterventionStatus.RebootRequired => new(CleanupStepStatus.Completed, before, after, errors),
                InterventionStatus.Cancelled => new(CleanupStepStatus.Cancelled, before, after, [.. errors, "Nettoyage annulé."]),
                InterventionStatus.PartialFailure when response.ExitCode is 2 or 3 => new(CleanupStepStatus.Failed, before, after, errors),
                InterventionStatus.PartialFailure => new(CleanupStepStatus.PartialFailure, before, after,
                    errors.Length > 0 ? errors : [PartialError(zone, response.ExitCode)]),
                _ => new(CleanupStepStatus.Failed, before, after, [string.IsNullOrWhiteSpace(response.ReadableError)
                    ? "Droits administrateur refusés ou assistant indisponible : aucune suppression." : response.ReadableError])
            };
            if (zone == CleanupZoneId.WindowsUpdateCache)
            {
                const string done = "VIRGIL|cleanup|DONE|";
                var line = lines.LastOrDefault(l => l.StartsWith(done, StringComparison.Ordinal));
                if (line is not null && line[done.Length..].Split('|') is [var count, var remaining, var size] &&
                    int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out var files) &&
                    int.TryParse(remaining, NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
                    long.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes))
                    result = result with { DeletedFiles = files, DeletedBytes = bytes };
            }
            return Finish(result);
        }
        catch (OperationCanceledException)
        {
            return Finish(new(CleanupStepStatus.Cancelled, before, ReadFreeSpace(), ["Nettoyage annulé."]));
        }
        catch (Exception ex)
        {
            return Finish(new(CleanupStepStatus.Failed, before, ReadFreeSpace(), [$"Nettoyage Windows impossible : {ex.Message}"]));
        }

        SystemCleanupResult Finish(SystemCleanupResult result)
        {
            if (zone != CleanupZoneId.WindowsOld) return result;
            const string hint = "Windows.old : utilisez Paramètres > Système > Stockage > Fichiers temporaires, case « Installation(s) précédente(s) de Windows ».";
            if (result.Status != CleanupStepStatus.Completed)
                return result with { Errors = [.. result.Errors, hint] };

            bool exists;
            try
            {
                exists = windowsOldExists?.Invoke() ??
                    Directory.Exists(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Windows.old"));
            }
            catch { exists = true; }
            return exists
                ? result with
                {
                    Status = CleanupStepStatus.PartialFailure,
                    Errors = ["Windows.old est toujours présent : Windows n'a pas supprimé l'ancienne installation.", hint]
                }
                : result with { Errors = [] };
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
        CleanupZoneId.WindowsOld => $"Windows.old : l'outil Windows a renvoyé le code {code}.",
        _ => $"Anciennes mises à jour Windows : DISM a renvoyé le code {code}. Redémarrez le PC puis relancez le nettoyage."
    };
}
