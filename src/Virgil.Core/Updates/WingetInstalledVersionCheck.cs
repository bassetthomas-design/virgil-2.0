using System.Text.RegularExpressions;
using Virgil.Contracts;
using Virgil.Core.Processes;

namespace Virgil.Core.Updates;

public sealed class WingetInstalledVersionCheck(
    Func<ProcessRunRequest, CancellationToken, Task<ProcessRunResult>> readList)
{
    public async Task<WingetInstalledVersionResult> CheckAsync(string executable, UpdateItem item,
        WingetCapabilities capabilities, CancellationToken token)
    {
        var arguments = new List<string> { "list", "--id", item.Id, "--exact" };
        if (IsValidSource(item.SourceName)) arguments.AddRange(["--source", item.SourceName]);
        if (capabilities.SupportsDisableInteractivity) arguments.Add("--disable-interactivity");

        var result = await readList(new(executable, arguments, TimeSpan.FromSeconds(60)), token).ConfigureAwait(false);
        var installed = result is { ExitCode: 0, TimedOut: false, Cancelled: false, LaunchError: null } && !token.IsCancellationRequested
            ? ReadVersion(result.StandardOutput, item.Id) : null;
        return new(installed, installed is not null && string.Equals(installed, item.AvailableVersion, StringComparison.Ordinal));
    }

    internal static bool IsValidSource(string? source) =>
        !string.IsNullOrEmpty(source) && source.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');

    private static string? ReadVersion(string output, string packageId)
    {
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        var versions = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 1; index < lines.Length; index++)
        {
            var separator = lines[index].Trim();
            if (separator.Length < 3 || !separator.All(character => character == '-')) continue;
            var columns = Regex.Matches(lines[index - 1], @"\S+");
            if (columns.Count < 3) continue;

            var idStart = columns[1].Index;
            var versionStart = columns[2].Index;
            for (var row = index + 1; row < lines.Length && !string.IsNullOrWhiteSpace(lines[row]); row++)
            {
                var line = lines[row];
                if (line.Length <= versionStart ||
                    !line[idStart..versionStart].Trim().Equals(packageId, StringComparison.OrdinalIgnoreCase)) continue;
                var end = columns.Count > 3 ? Math.Min(line.Length, columns[3].Index) : line.Length;
                var version = line[versionStart..end].Trim();
                if (version.Length == 0 || version.Any(char.IsWhiteSpace) || version.Contains('…') ||
                    version.StartsWith('<') || version.StartsWith('>') ||
                    version.Equals("Unknown", StringComparison.OrdinalIgnoreCase) || version.Equals("Inconnu", StringComparison.OrdinalIgnoreCase))
                    return null;
                versions.Add(version);
            }
        }
        return versions.Count == 1 ? versions.Single() : null;
    }
}

public sealed record WingetInstalledVersionResult(string? InstalledVersion, bool Confirmed)
{
    public string FailureMessage(string expectedVersion) => InstalledVersion is { } version
        ? $"Installation terminée (code 0), mais la version installée ({version}) n'est pas celle attendue ({expectedVersion})."
        : "Installation terminée (code 0), mais la version installée n'a pas pu être confirmée.";
}
