using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Processes;

namespace Virgil.Core.Resources;

public interface IFullShutdownRequester
{
    Task<bool> RequestAsync(ConfirmedPlan? plan, CancellationToken cancellationToken);
}

public sealed class FullShutdownRequester(IProcessRunner runner, IConfirmedPlanGate gate) : IFullShutdownRequester
{
    private static readonly ProcessLaunchRequest Request = new(
        Path.Combine(Environment.SystemDirectory, "shutdown.exe"), Array.AsReadOnly(new[] { "/s", "/t", "0" }),
        UseShellExecute: false, WindowMode: ProcessWindowMode.Hidden, WaitForExit: true);

    public static ActionPreview CreatePreview() => new(
        "resources.full-shutdown", "Éteindre le PC ?", RiskLevel.Low, [Request.FileName],
        new Dictionary<string, string>(StringComparer.Ordinal) { ["Arguments"] = string.Join(" ", Request.Arguments) },
        ["Arrêt complet du PC demandé."], false, false, Reversibility.None, []);

    public async Task<bool> RequestAsync(ConfirmedPlan? plan, CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested || !gate.TryConsume(plan, CreatePreview()).IsAccepted)
                return false;

            var result = await runner.LaunchAsync(Request, cancellationToken).ConfigureAwait(false);
            return result is { Started: true, ExitCode: 0, LaunchError: null };
        }
        catch
        {
            return false;
        }
    }
}
