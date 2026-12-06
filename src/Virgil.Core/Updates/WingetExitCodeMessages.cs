using Virgil.Core.Processes;

namespace Virgil.Core.Updates;

public static class WingetExitCodeMessages
{
    public static (string Message, bool AlreadyCurrent) Describe(int exitCode, string? id, string? name, string output)
    {
        if (exitCode is unchecked((int)0x8A15002B) or unchecked((int)0x8A15004F))
            return ("Application à jour.", true);

        var inUse = exitCode is unchecked((int)0x8A150101) or unchecked((int)0x8A150103) or unchecked((int)0x8A150111);
        var powerShell = string.Equals(id, "Microsoft.PowerShell", StringComparison.OrdinalIgnoreCase)
            || string.Equals(id, "Microsoft.PowerShell.Preview", StringComparison.OrdinalIgnoreCase)
            || name?.StartsWith("PowerShell 7", StringComparison.OrdinalIgnoreCase) == true;
        if (powerShell && inUse)
            return ("Fermez PowerShell 7, puis réessayez.", false);
        if (inUse)
            return ("Cette application est en cours d'exécution. Fermez-la, puis réessayez.", false);

        var message = exitCode switch
        {
            unchecked((int)0x8A150114) or unchecked((int)0x8A150076)
                => "L'installeur nécessite une interaction ou ne permet pas une mise à jour silencieuse.",
            unchecked((int)0x8A150041) => "Les conditions du paquet n'ont pas été acceptées.",
            unchecked((int)0x8A150014) => "Mise à jour non terminée : paquet introuvable dans cette source (code 0x8A150014). Relancez l'analyse.",
            3010 => "Redémarrage nécessaire (code 3010).",
            _ => $"Mise à jour non terminée (code WinGet {exitCode})."
        };
        return (message, false);
    }

    internal static string CompactOutput(ProcessRunResult result) =>
        string.Join("\n", new[] { result.StandardOutput, result.StandardError }
            .SelectMany(value => value.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Take(8));

    public static (string Message, bool AlreadyCurrent) Describe(ProcessRunResult result, string? id, string? name) =>
        Describe(result.ExitCode, id, name, CompactOutput(result));
}
