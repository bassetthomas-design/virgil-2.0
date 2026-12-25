using System.Globalization;
using System.Text;
using Virgil.Contracts;
using Virgil.Core.Reports;

namespace Virgil.Core.LocalAi;

/// <summary>Projects sanitized reports onto the fields available to the local model.</summary>
public static class LocalAiReportContextBuilder
{
    public const int DefaultMaxCharacters = 12_000;
    public const string EmptyReportsMessage = "Aucun rapport n’est encore enregistré dans l’historique de Virgil : aucune mesure de ce PC n’est disponible pour le moment.";
    public const string TruncatedMarker = "[Rapport tronqué pour rester dans la limite du contexte local.]";

    public static string Build(
        IReadOnlyList<ReportEntry> reports,
        IReportSanitizer? sanitizer = null,
        int maxCharacters = DefaultMaxCharacters)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxCharacters, 100);

        if (reports.Count == 0)
        {
            return EmptyReportsMessage;
        }

        sanitizer ??= new ReportSanitizer();
        var context = new StringBuilder(Math.Min(maxCharacters, DefaultMaxCharacters));

        foreach (var report in reports)
        {
            if (context.Length > 0)
            {
                context.Append('\n');
            }

            AppendReport(context, sanitizer.Sanitize(report));
        }

        while (context.Length > 0 && char.IsWhiteSpace(context[^1]))
        {
            context.Length--;
        }

        return context.Length <= maxCharacters ? context.ToString() : Truncate(context, maxCharacters);
    }

    private static void AppendReport(StringBuilder context, ReportEntry report)
    {
        AppendField(context, "Date", report.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        AppendField(context, nameof(report.Kind), report.Kind.ToString());
        AppendField(context, nameof(report.Module), report.Module);
        AppendField(context, nameof(report.Severity), report.Severity.ToString());
        AppendField(context, nameof(report.Status), report.Status);
        AppendField(context, nameof(report.Title), report.Title);
        AppendField(context, nameof(report.Summary), report.Summary);
        if (report.RestartRequired)
        {
            AppendField(context, nameof(report.RestartRequired), "true");
        }

        AppendField(context, nameof(report.SimpleView), report.SimpleView);
        if (report.Errors.Count > 0)
        {
            context.Append(nameof(report.Errors)).Append(":\n");
            foreach (var error in report.Errors)
            {
                context.Append("  - ").Append(NormalizeText(error, "    ")).Append('\n');
            }
        }

        AppendActions(context, nameof(report.ProposedActions), report.ProposedActions);
        AppendActions(context, nameof(report.ExecutedActions), report.ExecutedActions);
        AppendActions(context, nameof(report.SkippedActions), report.SkippedActions);
        AppendField(context, nameof(report.TechnicalDetails), report.TechnicalDetails);
    }

    private static void AppendActions(StringBuilder context, string label, IReadOnlyList<ReportAction> actions)
    {
        if (actions.Count == 0)
        {
            return;
        }

        context.Append(label).Append(":\n");
        foreach (var action in actions)
        {
            AppendField(context, nameof(action.Name), action.Name, "  - ", includeEmpty: true);
            AppendField(context, nameof(action.Status), action.Status.ToString(), "    ");
            AppendField(context, nameof(action.Risk), action.Risk, "    ");
            AppendField(context, nameof(action.ReadableError), action.ReadableError, "    ");
            if (action.RestartRequired)
            {
                AppendField(context, nameof(action.RestartRequired), "true", "    ");
            }

            AppendField(context, nameof(action.TechnicalDetails), action.TechnicalDetails, "    ");
        }
    }

    private static void AppendField(
        StringBuilder context,
        string label,
        string? value,
        string indent = "",
        bool includeEmpty = false)
    {
        var text = NormalizeText(value, indent.Length == 0 ? "  " : "    ");
        if (includeEmpty || text.Length > 0)
        {
            context.Append(indent).Append(label).Append(": ").Append(text).Append('\n');
        }
    }

    private static string NormalizeText(string? value, string continuationIndent)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var safe = LocalAiPrompt.NeutralizeTags(value).Replace("\r\n", "\n", StringComparison.Ordinal);
        var normalized = new StringBuilder(safe.Length);
        foreach (var character in safe)
        {
            if (character is '\n' or '\r' or '\u0085' or '\u2028' or '\u2029')
            {
                normalized.Append('\n').Append(continuationIndent);
            }
            else
            {
                normalized.Append(char.IsControl(character) ? ' ' : character);
            }
        }

        return normalized.ToString().Trim();
    }

    private static string Truncate(StringBuilder context, int maxCharacters)
    {
        // Keep the marker inside the budget and avoid cutting through a word or surrogate pair.
        var length = maxCharacters - TruncatedMarker.Length - 1;
        while (length > 0 && !char.IsWhiteSpace(context[length]) && !char.IsWhiteSpace(context[length - 1]))
        {
            length--;
        }

        var prefix = context.ToString(0, length).TrimEnd();
        return $"{prefix}\n{TruncatedMarker}";
    }
}
