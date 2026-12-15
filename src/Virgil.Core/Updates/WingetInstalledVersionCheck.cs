using System.Text.RegularExpressions;
using Virgil.Contracts;
using Virgil.Core.Processes;

namespace Virgil.Core.Updates;

public sealed class WingetInstalledVersionCheck(IProcessRunner runner)
{
    public async Task<WingetInstalledVersionResult> CheckAsync(string executable, UpdateItem item,
        WingetCapabilities capabilities, CancellationToken token)
    {
        var arguments = new List<string> { "list", "--id", item.Id, "--exact" };
        if (IsValidSource(item.SourceName)) arguments.AddRange(["--source", item.SourceName]);
        string[] scopeArgs = item.Scope is "machine" or "user" ? ["--scope", item.Scope] : [];
        arguments.AddRange(scopeArgs);
        var searches = 0;
        string? problem = null;
        var catalogUnavailable = false;
        ProcessRunResult? lastRun = null;

        var exact = await SearchAsync(arguments, filterSource: false).ConfigureAwait(false);
        if (exact.Rows.Count > 0 || !exact.Empty) return MakeResult(exact.Rows, exactId: exact.Rows.Count > 0);

        var byId = await SearchAsync(["list", item.Id, .. scopeArgs], filterSource: true).ConfigureAwait(false);
        if (byId.Rows.Count > 0 || (!byId.Empty && !byId.Failed) || !CanSearchName(item.Name))
            return MakeResult(byId.Rows);

        var byName = await SearchAsync(["list", "--name", item.Name, .. scopeArgs], filterSource: true).ConfigureAwait(false);
        return MakeResult(byName.Rows);

        async Task<(IReadOnlyList<string> Rows, bool Empty, bool Failed)> SearchAsync(List<string> args, bool filterSource)
        {
            if (capabilities.SupportsAcceptSourceAgreements) args.Add("--accept-source-agreements");
            if (capabilities.SupportsDisableInteractivity) args.Add("--disable-interactivity");
            var run = await runner.RunAsync(new(executable, args, TimeSpan.FromSeconds(60)), token).ConfigureAwait(false);
            lastRun = run;
            searches++;
            if (token.IsCancellationRequested)
                return ([], false, false);
            var output = WingetFailureText.Output(run);
            var rows = ReadRows(run.StandardOutput, item, filterSource);
            var catalog = WingetFailureText.Catalog(output);
            if (WingetFailureText.NoInstalledPackage(output) ||
                (run.ExitCode == unchecked((int)0x8A150014) && rows.Count == 0 && !catalog))
                return ([], true, false);

            if (WingetEvidence.Problem(run) is { } failure)
            {
                problem = failure;
                catalogUnavailable = catalog;
                return ([], false, true);
            }
            return (rows, false, false);
        }

        WingetInstalledVersionResult MakeResult(IReadOnlyList<string> rows, bool exactId = false)
        {
            var raw = rows.Count == 1 ? rows[0] : null;
            var installed = raw is not null && ReadableVersion(raw) ? raw : null;
            return new(installed, installed is not null && VersionsMatch(installed, item.AvailableVersion))
            {
                Matches = rows.Count, ExactIdFound = exactId, Searches = searches,
                RawVersion = installed is null ? raw : null, LastRun = lastRun,
                Problem = rows.Count == 0 ? problem : null,
                CatalogUnavailable = rows.Count == 0 && catalogUnavailable
            };
        }
    }

    private static bool CanSearchName(string name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 128 &&
        !name.StartsWith('-') && !name.Contains('…') && !name.Any(char.IsControl);

    private static bool ReadableVersion(string version) => version.Length > 0 && !version.Any(char.IsWhiteSpace) &&
        !version.Contains('…') && !version.StartsWith('<') && !version.StartsWith('>') &&
        !version.Equals("Unknown", StringComparison.OrdinalIgnoreCase) && !version.Equals("Inconnu", StringComparison.OrdinalIgnoreCase);

    public static bool VersionsMatch(string installed, string expected) =>
        string.Equals(installed, expected, StringComparison.Ordinal)
        || (Version.TryParse(installed, out var actualVersion) && Version.TryParse(expected, out var expectedVersion)
            && Normalize(actualVersion) == Normalize(expectedVersion));

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    public static bool IsValidSource(string? source) =>
        !string.IsNullOrEmpty(source) && source.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');

    private static IReadOnlyList<string> ReadRows(string output, UpdateItem item, bool filterSource)
    {
        var lines = output.ReplaceLineEndings("\n").Split('\n');
        var versions = new List<string>();
        for (var index = 1; index < lines.Length; index++)
        {
            var separator = lines[index].Trim();
            if (separator.Length < 3 || !separator.All(character => character == '-')) continue;
            var columns = Regex.Matches(lines[index - 1], @"\S+");
            if (columns.Count < 3) continue;

            var idStart = columns[1].Index;
            var versionStart = columns[2].Index;
            var lastColumn = columns[columns.Count - 1];
            var checkSource = filterSource && lastColumn.Value.Equals("Source", StringComparison.OrdinalIgnoreCase);
            for (var row = index + 1; row < lines.Length && !string.IsNullOrWhiteSpace(lines[row]); row++)
            {
                var line = lines[row];
                if (line.Length < versionStart ||
                    !line[idStart..versionStart].Trim().Equals(item.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (checkSource && line.Length > lastColumn.Index)
                {
                    var source = line[lastColumn.Index..].Trim();
                    if (source.Length > 0 && !source.Equals(item.SourceName, StringComparison.OrdinalIgnoreCase)) continue;
                }
                var end = columns.Count > 3 ? Math.Min(line.Length, columns[3].Index) : line.Length;
                versions.Add(line[versionStart..end].Trim());
            }
        }
        return versions;
    }
}

public sealed record WingetInstalledVersionResult(string? InstalledVersion, bool Confirmed)
{
    public int Matches { get; init; }
    public bool ExactIdFound { get; init; }
    public int Searches { get; init; }
    public string? RawVersion { get; init; }
    public string? Problem { get; init; }
    public bool CatalogUnavailable { get; init; }
    public ProcessRunResult? LastRun { get; init; }

    public string FailureMessage(string expectedVersion) => InstalledVersion is { } version
        ? $"Installation terminée (code 0), mais la version installée ({version}) n'est pas celle attendue ({expectedVersion})."
        : "Installation terminée (code 0), mais la version installée n'a pas pu être confirmée.";
}
