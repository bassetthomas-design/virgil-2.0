using System.Globalization;
using Virgil.Contracts;
using Virgil.Core.Reports;
using Xunit;

namespace Virgil.Tests;

public sealed class LotH1HistoryComparisonTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MissingReportShowsTheMinimum(bool firstMissing, bool secondMissing)
    {
        var comparison = HistoryReportComparer.Compare(firstMissing ? null : new(), secondMissing ? null : new());
        Assert.Equal(ReportComparisonOutcome.MissingReport, comparison.Outcome);
        Assert.Equal("Il faut au moins deux rapports pour comparer.", comparison.SummaryText);
    }

    [Fact]
    public void SameIdCannotBeCompared()
    {
        var report = new ReportEntry();
        var comparison = HistoryReportComparer.Compare(report, report with { Title = "Autre titre" });
        Assert.Equal(ReportComparisonOutcome.SameReport, comparison.Outcome);
        Assert.Equal("Les deux rapports sont identiques : choisissez deux rapports différents.", comparison.SummaryText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OrderIsIndependentOfArguments(bool sameDate)
    {
        var date = new DateTimeOffset(2026, 12, 26, 13, 30, 0, TimeSpan.Zero);
        var lowId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var highId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var before = new ReportEntry { Date = date, Id = sameDate ? lowId : highId };
        var after = new ReportEntry { Date = sameDate ? date : date.AddDays(1), Id = sameDate ? highId : lowId };

        var forward = HistoryReportComparer.Compare(before, after);
        var backward = HistoryReportComparer.Compare(after, before);
        Assert.Same(before, forward.Before);
        Assert.Same(after, forward.After);
        Assert.Same(forward.Before, backward.Before);
        Assert.Same(forward.After, backward.After);
        Assert.Equal(forward.SummaryText, backward.SummaryText);
        Assert.False(forward.DifferentKinds);
        Assert.Contains("Types différents : non", forward.SummaryText);
    }

    [Fact]
    public void SummaryUsesActualFieldsAndCountsWithDeterministicSets()
    {
        var before = new ReportEntry
        {
            Date = new DateTimeOffset(2026, 12, 25, 9, 15, 0, TimeSpan.Zero),
            Kind = ReportKind.DeepScan, Title = "Premier", Status = "À vérifier", Severity = ReportSeverity.Warning,
            RestartRequired = true,
            ProposedActions = [new() { Name = "Z" }, new() { Name = "A" }, new() { Name = "A" }],
            ExecutedActions = [new() { Name = "B" }],
            Errors = ["Persistante"]
        };
        var after = new ReportEntry
        {
            Date = before.Date.AddDays(1),
            Kind = ReportKind.QuickScan, Title = "Second", Status = "Terminé", Severity = ReportSeverity.Success,
            ExecutedActions = [new() { Name = "B" }, new() { Name = "B" }],
            SkippedActions = [new() { Name = "Z" }],
            Errors = ["Persistante", "Nouvelle"]
        };
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");
            var comparison = HistoryReportComparer.Compare(after, before);

            Assert.Equal(ReportComparisonOutcome.Compared, comparison.Outcome);
            Assert.True(comparison.DifferentKinds);
            Assert.Equal(["Action proposée : A", "Action proposée : Z"], comparison.ResolvedOrGone);
            Assert.Equal(["Action passée : Z", "Erreur : Nouvelle"], comparison.Added);
            Assert.Equal(["Action exécutée : B", "Erreur : Persistante"], comparison.Unchanged);
            const string expected =
                """
                COMPARAISON DE DEUX RAPPORTS
                Avant : 2026-12-25 09:15 - ANALYSE APPROFONDIE - Premier
                Après : 2026-12-26 09:15 - SCAN RAPIDE - Second
                Types différents : oui
                État : À vérifier → Terminé
                Gravité : ATTENTION → SUCCÈS
                Redémarrage requis : oui → non
                Actions proposées : 3 → 0
                Actions exécutées : 1 → 2
                Actions passées : 0 → 1
                Erreurs : 1 → 2
                Résolus ou disparus
                - Action proposée : A
                - Action proposée : Z
                Nouveaux
                - Action passée : Z
                - Erreur : Nouvelle
                Inchangés
                - Action exécutée : B
                - Erreur : Persistante
                """;
            Assert.Equal(expected.ReplaceLineEndings("\n"), comparison.SummaryText);
            Assert.DoesNotContain('\r', comparison.SummaryText);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void EmptySetsAreDisplayedAndEqualFieldsGetAFinalLine()
    {
        var before = new ReportEntry();
        var after = before with { Id = Guid.NewGuid(), Date = before.Date.AddDays(1), Title = "Autre titre" };
        var comparison = HistoryReportComparer.Compare(before, after);

        Assert.Empty(comparison.ResolvedOrGone);
        Assert.Empty(comparison.Added);
        Assert.Empty(comparison.Unchanged);
        Assert.EndsWith("Résolus ou disparus\nAucun\nNouveaux\nAucun\nInchangés\nAucun\n" +
            "Les deux rapports sont identiques sur les champs comparés.", comparison.SummaryText);
    }

    [Fact]
    public void EmptyTextsAndOrdinalDifferencesArePreserved()
    {
        var before = new ReportEntry { Errors = ["a", ""] };
        var after = before with { Id = Guid.NewGuid(), Date = before.Date.AddDays(1), Errors = ["A", ""] };

        var comparison = HistoryReportComparer.Compare(before, after);

        Assert.Equal("Erreur : a", Assert.Single(comparison.ResolvedOrGone));
        Assert.Equal("Erreur : A", Assert.Single(comparison.Added));
        Assert.Equal("Erreur : ", Assert.Single(comparison.Unchanged));
    }
}
