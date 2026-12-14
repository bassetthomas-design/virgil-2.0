using Virgil.Core.Actions;
using Virgil.Core.Processes;
using System.Diagnostics;
using Virgil.Contracts;

namespace Virgil.Core.Updates;

public sealed class WingetUpdateExecutionService : IUpdateExecutionService
{
    private readonly IConfirmedPlanGate _gate;
    private readonly WingetAvailabilityService _availabilityService;
    private readonly IProcessRunner _processRunner;
    private readonly WingetInstalledVersionCheck? _versionCheck;

    public WingetUpdateExecutionService(IProcessRunner processRunner, IConfirmedPlanGate gate, WingetInstalledVersionCheck? versionCheck = null)
        : this(new WingetAvailabilityService(processRunner), processRunner, gate, versionCheck)
    {
    }

    public WingetUpdateExecutionService(
        WingetAvailabilityService availabilityService,
        IProcessRunner processRunner,
        IConfirmedPlanGate gate,
        WingetInstalledVersionCheck? versionCheck = null)
    {
        _gate = gate;
        _availabilityService = availabilityService;
        _processRunner = processRunner;
        _versionCheck = versionCheck;
    }

    public async Task<UpdateExecutionResult> ExecuteAsync(UpdateItem item, ConfirmedPlan? plan, CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.Now;
        var stopwatch = Stopwatch.StartNew();

        if (item.IsIdTruncated || item.Id.Contains('…') || item.RiskLevel == UpdateRiskLevel.CriticalInformationOnly ||
            item.Source is UpdateSource.Driver or UpdateSource.FirmwareInformation)
        {
            stopwatch.Stop();
            return BuildResult(item, UpdateItemStatus.InformationOnly, startedAt, stopwatch.Elapsed,
                "Information uniquement. Aucune installation effectuée.",
                "Exécution bloquée par garde-fou.");
        }

        if (string.IsNullOrWhiteSpace(item.Id))
        {
            stopwatch.Stop();
            return BuildResult(item, UpdateItemStatus.Failed, startedAt, stopwatch.Elapsed,
                "Mise à jour ignorée : identifiant manquant.",
                "Aucun --id exact disponible.");
        }

        // Le hash du plan valide AvailableVersion ; l'execution epingle cette valeur sans re-scan.
        if (!IsValidPackageVersion(item.AvailableVersion))
        {
            stopwatch.Stop();
            return BuildResult(item, UpdateItemStatus.Failed, startedAt, stopwatch.Elapsed,
                "Mise à jour bloquée : version confirmée manquante ou invalide. Aucune installation effectuée.",
                "Aucun --version exact disponible.");
        }

        var winget = await _availabilityService.DetectAsync(cancellationToken).ConfigureAwait(false);
        if (!winget.IsAvailable || string.IsNullOrWhiteSpace(winget.ExecutablePath))
        {
            stopwatch.Stop();
            return BuildResult(item, UpdateItemStatus.Failed, startedAt, stopwatch.Elapsed,
                "WinGet indisponible. Aucune action effectuée.",
                winget.Message);
        }

        // La source exécutée doit aussi figurer dans la commande liée au plan.
        var source = WingetInstalledVersionCheck.IsValidSource(item.SourceName) ? item.SourceName : null;
        var previewSource = item.CommandPreview is { Arguments: var previewArguments } &&
            previewArguments.Count >= 6 && previewArguments[4] == "--source" ? previewArguments[5] : null;
        if (!string.Equals(source, previewSource, StringComparison.Ordinal))
            return BuildResult(item, UpdateItemStatus.Failed, startedAt, stopwatch.Elapsed,
                "Source WinGet non confirmée. Relancez l'analyse.", "Source différente de la commande confirmée.");

        var validation = _gate.TryConsume(plan, UpdateActionPreviewFactory.Create(item));
        if (!validation.IsAccepted)
        {
            stopwatch.Stop();
            return BuildResult(item, UpdateItemStatus.Cancelled, startedAt, stopwatch.Elapsed,
                "Installation annulée.\n" + validation.Message, validation.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var capabilities = WingetAvailabilityService.GetCapabilities(winget.Version);
        var evidence = await WingetEvidence.RunAsync(_processRunner, _versionCheck ?? new(_processRunner),
            winget.ExecutablePath, item, capabilities, cancellationToken).ConfigureAwait(false);
        return BuildResult(item, evidence.Success ? UpdateItemStatus.Completed : UpdateItemStatus.Failed,
            startedAt, stopwatch.Elapsed, evidence.Message, evidence.TechnicalDetails ?? evidence.Message);
    }

    public UpdateExecutionResult Skip(UpdateItem item)
    {
        return BuildResult(item, UpdateItemStatus.Skipped, DateTimeOffset.Now, TimeSpan.Zero,
            $"Mise à jour passée : {item.Name}.",
            "Choix utilisateur.");
    }

    public UpdateExecutionResult Cancel(UpdateItem item)
    {
        return BuildResult(item, UpdateItemStatus.Cancelled, DateTimeOffset.Now, TimeSpan.Zero,
            "Séquence annulée par l'utilisateur.",
            "Annulation utilisateur.");
    }

    public UpdateSessionReport CreateReport(
        DateTimeOffset startedAt,
        IReadOnlyList<UpdateExecutionResult> results,
        IReadOnlyList<string> errors)
    {
        return new UpdateSessionReport
        {
            StartedAt = startedAt,
            Duration = DateTimeOffset.Now - startedAt,
            Results = results,
            Errors = errors
        };
    }

    private static bool IsValidPackageVersion(string? version)
    {
        // Un seul jeton explicite : pas d'option, de guillemet ou de valeur inconnue.
        return !string.IsNullOrWhiteSpace(version)
            && version.Length <= 128
            && char.IsAsciiLetterOrDigit(version[0])
            && version.Any(char.IsAsciiDigit)
            && version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '+' or '~');
    }

    private static IReadOnlyList<string> BuildPinnedUpgradeArguments(
        string packageId, string version, WingetCapabilities capabilities, string? source)
    {
        var arguments = BuildUpgradeArguments(packageId, capabilities, source).ToList();
        arguments.InsertRange(WingetInstalledVersionCheck.IsValidSource(source) ? 6 : 3, new[] { "--version", version });
        return arguments;
    }

    public static IReadOnlyList<string> BuildUpgradeArguments(string packageId, WingetCapabilities capabilities, string? source = null)
    {
        var arguments = new List<string>
        {
            "upgrade",
            "--id",
            packageId,
            "--exact"
        };
        if (WingetInstalledVersionCheck.IsValidSource(source)) arguments.AddRange(["--source", source!]);
        if (capabilities.SupportsAcceptPackageAgreements)
        {
            arguments.Add("--accept-package-agreements");
        }

        if (capabilities.SupportsAcceptSourceAgreements)
        {
            arguments.Add("--accept-source-agreements");
        }

        if (capabilities.SupportsDisableInteractivity)
        {
            arguments.Add("--disable-interactivity");
        }

        return arguments;
    }

    private static UpdateExecutionResult BuildResult(
        UpdateItem item,
        UpdateItemStatus status,
        DateTimeOffset startedAt,
        TimeSpan duration,
        string userMessage,
        string technicalDetails)
    {
        return new UpdateExecutionResult
        {
            Item = item with { Status = status },
            Status = status,
            StartedAt = startedAt,
            Duration = duration,
            UserMessage = userMessage,
            TechnicalDetails = technicalDetails
        };
    }

    private static string CompactTechnicalOutput(ProcessRunResult result)
    {
        var output = WingetExitCodeMessages.CompactOutput(result);
        return string.IsNullOrWhiteSpace(output)
            ? $"WinGet exit code {result.ExitCode}."
            : $"WinGet exit code {result.ExitCode}.\n{output}";
    }
}
