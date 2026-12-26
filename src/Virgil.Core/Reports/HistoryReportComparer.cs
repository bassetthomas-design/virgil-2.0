using System.Globalization;
using Virgil.Contracts;

namespace Virgil.Core.Reports;

public enum ReportComparisonOutcome { Compared, MissingReport, SameReport }

public sealed record ReportComparison
{
    public ReportComparisonOutcome Outcome { get; init; }
    public ReportEntry? Before { get; init; }
    public ReportEntry? After { get; init; }
    public bool DifferentKinds { get; init; }
    public IReadOnlyList<string> ResolvedOrGone { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Added { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Unchanged { get; init; } = Array.Empty<string>();
    public string SummaryText { get; init; } = string.Empty;
}

public static class HistoryReportComparer
{
    public static ReportComparison Compare(ReportEntry? first, ReportEntry? second)
    {
        if (first is null || second is null)
        {
            return new ReportComparison
            {
                Outcome = ReportComparisonOutcome.MissingReport,
                SummaryText = "Il faut au moins deux rapports pour comparer."
            };
        }

        if (first.Id == second.Id)
        {
            return new ReportComparison
            {
                Outcome = ReportComparisonOutcome.SameReport,
                SummaryText = "Les deux rapports sont identiques : choisissez deux rapports différents."
            };
        }

        var (before, after) = first.Date < second.Date ||
            (first.Date == second.Date && first.Id.CompareTo(second.Id) < 0)
            ? (first, second)
            : (second, first);
        var beforeItems = Items(before);
        var afterItems = Items(after);
        var resolved = beforeItems.Except(afterItems, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var added = afterItems.Except(beforeItems, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var unchanged = beforeItems.Intersect(afterItems, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var differentKinds = before.Kind != after.Kind;

        var lines = new List<string>
        {
            "COMPARAISON DE DEUX RAPPORTS",
            $"Avant : {Describe(before)}",
            $"Après : {Describe(after)}",
            $"Types différents : {YesNo(differentKinds)}",
            $"État : {before.Status} → {after.Status}",
            $"Gravité : {SeverityLabel(before.Severity)} → {SeverityLabel(after.Severity)}",
            $"Redémarrage requis : {YesNo(before.RestartRequired)} → {YesNo(after.RestartRequired)}",
            $"Actions proposées : {Counts(before.ProposedActions, after.ProposedActions)}",
            $"Actions exécutées : {Counts(before.ExecutedActions, after.ExecutedActions)}",
            $"Actions passées : {Counts(before.SkippedActions, after.SkippedActions)}",
            $"Erreurs : {Counts(before.Errors, after.Errors)}"
        };
        AppendSection(lines, "Résolus ou disparus", resolved);
        AppendSection(lines, "Nouveaux", added);
        AppendSection(lines, "Inchangés", unchanged);

        if (before.Status == after.Status && before.Severity == after.Severity &&
            before.RestartRequired == after.RestartRequired &&
            before.ProposedActions.Count == after.ProposedActions.Count &&
            before.ExecutedActions.Count == after.ExecutedActions.Count &&
            before.SkippedActions.Count == after.SkippedActions.Count &&
            before.Errors.Count == after.Errors.Count && resolved.Length == 0 && added.Length == 0)
        {
            lines.Add("Les deux rapports sont identiques sur les champs comparés.");
        }

        return new ReportComparison
        {
            Outcome = ReportComparisonOutcome.Compared,
            Before = before,
            After = after,
            DifferentKinds = differentKinds,
            ResolvedOrGone = resolved,
            Added = added,
            Unchanged = unchanged,
            SummaryText = string.Join("\n", lines).ReplaceLineEndings("\n")
        };
    }

    private static IEnumerable<string> Items(ReportEntry report) =>
        report.ProposedActions.Select(action => $"Action proposée : {action.Name}")
            .Concat(report.ExecutedActions.Select(action => $"Action exécutée : {action.Name}"))
            .Concat(report.SkippedActions.Select(action => $"Action passée : {action.Name}"))
            .Concat(report.Errors.Select(error => $"Erreur : {error}"));

    private static void AppendSection(List<string> lines, string heading, IReadOnlyList<string> items)
    {
        lines.Add(heading);
        if (items.Count == 0)
        {
            lines.Add("Aucun");
            return;
        }

        lines.AddRange(items.Select(item => $"- {item}"));
    }

    private static string Describe(ReportEntry report) =>
        $"{report.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} - {KindLabel(report.Kind)} - {report.Title}";

    private static string Counts<T>(IReadOnlyList<T> before, IReadOnlyList<T> after) =>
        FormattableString.Invariant($"{before.Count} → {after.Count}");

    private static string YesNo(bool value) => value ? "oui" : "non";

    private static string KindLabel(ReportKind kind) => kind switch
    {
        ReportKind.QuickScan => "SCAN RAPIDE",
        ReportKind.DeepScan => "ANALYSE APPROFONDIE",
        ReportKind.Cleanup => "NETTOYAGE",
        ReportKind.Updates => "MISES À JOUR",
        ReportKind.Interventions => "INTERVENTIONS",
        ReportKind.Resources => "RESSOURCES",
        ReportKind.ApplicationManagement => "APPLICATIONS",
        _ => kind.ToString().ToUpperInvariant()
    };

    private static string SeverityLabel(ReportSeverity severity) => severity switch
    {
        ReportSeverity.Success => "SUCCÈS",
        ReportSeverity.Warning => "ATTENTION",
        ReportSeverity.Error => "ERREUR",
        ReportSeverity.Critical => "CRITIQUE",
        _ => "INFO"
    };
}
