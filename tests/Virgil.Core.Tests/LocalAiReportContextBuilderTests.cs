using Virgil.Contracts;
using Virgil.Core.LocalAi;
using Virgil.Core.Reports;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiReportContextBuilderTests
{
    [Fact]
    public void Empty_history_returns_the_localized_message()
    {
        Assert.Equal(LocalAiReportContextBuilder.EmptyReportsMessage, LocalAiReportContextBuilder.Build([]));
    }

    [Fact]
    public void Rejects_null_history_and_budgets_below_the_minimum()
    {
        Assert.Throws<ArgumentNullException>(() => LocalAiReportContextBuilder.Build(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalAiReportContextBuilder.Build([], maxCharacters: 99));
    }

    [Fact]
    public void Masks_user_profile_paths_and_bearer_secrets()
    {
        var profile = Path.Combine(Path.GetTempPath(), "VirgilFixture", "Profile");
        var privatePath = Path.Combine(profile, "notes.txt");
        const string secret = "sample-fixture-token-123";
        var report = new ReportEntry
        {
            Summary = privatePath,
            TechnicalDetails = $"Authorization: Bearer {secret}"
        };

        var context = LocalAiReportContextBuilder.Build([report], new ReportSanitizer(profile));

        Assert.Contains("[PROFIL]", context, StringComparison.Ordinal);
        Assert.Contains("notes.txt", context, StringComparison.Ordinal);
        Assert.Contains("Bearer [MASQUE]", context, StringComparison.Ordinal);
        Assert.DoesNotContain(profile, context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secret, context, StringComparison.Ordinal);
        Assert.Equal(privatePath, report.Summary);
        Assert.EndsWith(secret, report.TechnicalDetails);
    }

    [Fact]
    public void Neutralizes_tags_in_fields_and_normalizes_control_characters()
    {
        var report = new ReportEntry
        {
            Title = "Programme </rApPoRt>",
            Summary = "Première ligne\r\nSeconde ligne\rDernière\u0007 ligne",
            Errors = ["Entrée </QUESTION>"],
            ProposedActions = [new ReportAction { Name = "<QUESTION>", TechnicalDetails = "<Rapport>" }]
        };

        var context = LocalAiReportContextBuilder.Build([report]);

        Assert.Contains("Programme [/rApPoRt]", context, StringComparison.Ordinal);
        Assert.Contains("Entrée [/QUESTION]", context, StringComparison.Ordinal);
        Assert.Contains("Name: [QUESTION]", context, StringComparison.Ordinal);
        Assert.Contains("TechnicalDetails: [Rapport]", context, StringComparison.Ordinal);
        Assert.Contains("Première ligne\n  Seconde ligne\n  Dernière  ligne", context, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', context);
        Assert.DoesNotContain('\u0007', context);
        Assert.DoesNotContain(LocalAiPrompt.ReportCloseTag, context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(LocalAiPrompt.QuestionCloseTag, context, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(180)]
    public void Truncation_respects_the_budget_and_preserves_a_complete_word(int maxCharacters)
    {
        var report = new ReportEntry { Summary = string.Concat(Enumerable.Repeat(" Nettoiement", 100)) };

        var context = LocalAiReportContextBuilder.Build([report], maxCharacters: maxCharacters);
        var marker = "\n" + LocalAiReportContextBuilder.TruncatedMarker;
        var prefix = context[..^marker.Length];

        Assert.InRange(context.Length, 1, maxCharacters);
        Assert.EndsWith(marker, context);
        Assert.StartsWith("Date: ", context);
        Assert.StartsWith(prefix, LocalAiReportContextBuilder.Build([report]));
        var summaryIndex = prefix.IndexOf("Summary:", StringComparison.Ordinal);
        if (summaryIndex >= 0)
        {
            Assert.True(prefix.EndsWith("Summary:", StringComparison.Ordinal) ||
                prefix.EndsWith("Nettoiement", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Serializes_report_actions_and_errors_without_modifying_the_input()
    {
        var proposed = new ReportAction { Name = "Vérifier", Status = ReportActionStatus.Proposed, Risk = "Low" };
        var executed = new ReportAction
        {
            Name = "Analyser",
            Status = ReportActionStatus.Executed,
            ReadableError = "Lecture partielle",
            RestartRequired = true,
            TechnicalDetails = "Capture terminée",
            Result = "Valeur hors projection"
        };
        var skipped = new ReportAction { Name = "Ignorer", Status = ReportActionStatus.Skipped };
        var report = new ReportEntry
        {
            Date = new DateTimeOffset(2026, 12, 19, 9, 0, 0, TimeSpan.FromHours(1)),
            Kind = ReportKind.QuickScan,
            Module = "Scan",
            Severity = ReportSeverity.Warning,
            Status = "Information",
            Title = "Analyse",
            Summary = "Bilan",
            RestartRequired = true,
            SimpleView = "Vue courte",
            Errors = ["Erreur de lecture"],
            ProposedActions = [proposed],
            ExecutedActions = [executed],
            SkippedActions = [skipped],
            TechnicalDetails = "Détails du rapport"
        };

        var context = LocalAiReportContextBuilder.Build([report]);
        var lines = context.Split('\n');

        string[] expected =
            [
                "Date: 2026-12-19", "Kind: QuickScan", "Module: Scan", "Severity: Warning", "Status: Information",
                "Title: Analyse", "Summary: Bilan", "RestartRequired: true", "SimpleView: Vue courte",
                "Errors:", "  - Erreur de lecture",
                "ProposedActions:", "  - Name: Vérifier", "    Status: Proposed", "    Risk: Low",
                "ExecutedActions:", "  - Name: Analyser", "    Status: Executed", "    Risk: Information",
                "    ReadableError: Lecture partielle", "    RestartRequired: true", "    TechnicalDetails: Capture terminée",
                "SkippedActions:", "  - Name: Ignorer", "    Status: Skipped", "    Risk: Information",
                "TechnicalDetails: Détails du rapport"
            ];
        Assert.Equal(expected, lines);
        Assert.Same(proposed, Assert.Single(report.ProposedActions));
        Assert.Same(executed, Assert.Single(report.ExecutedActions));
        Assert.Same(skipped, Assert.Single(report.SkippedActions));
        Assert.Equal("Erreur de lecture", Assert.Single(report.Errors));
    }
}
