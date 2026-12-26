using System.IO;
using System.Xml.Linq;
using Virgil.App.Services;
using Virgil.App.ViewModels;
using Virgil.Contracts;
using Virgil.Core.Reports;
using Xunit;

namespace Virgil.Tests;

public sealed class LotH1HistoryComparisonTests
{
    private const string ReferencePrompt = "Rapport de référence choisi. Cliquez sur COMPARER sur un second rapport.";

    [Fact]
    public async Task SingleReportShowsMinimumAfterClick()
    {
        var (viewModel, _) = Create(new ReportEntry());
        Assert.False(viewModel.IsComparisonVisible);
        Assert.Empty(viewModel.ComparisonText);

        await viewModel.RefreshAsync();
        Assert.Single(viewModel.Items).CompareCommand.Execute(null);
        Assert.True(viewModel.IsComparisonVisible);
        Assert.Equal("Il faut au moins deux rapports pour comparer.", viewModel.ComparisonText);
    }

    [Fact]
    public async Task SecondClickAndRefreshResetTheReference()
    {
        var first = new ReportEntry { Title = "Premier" };
        var second = new ReportEntry { Title = "Second", Date = first.Date.AddDays(-1) };
        var (viewModel, services) = Create(first, second);
        await viewModel.RefreshAsync();

        viewModel.Items[0].CompareCommand.Execute(null);
        Assert.True(viewModel.IsComparisonVisible);
        Assert.Equal(ReferencePrompt, viewModel.ComparisonText);
        viewModel.Items[1].CompareCommand.Execute(null);
        Assert.Equal(HistoryReportComparer.Compare(first, second).SummaryText, viewModel.ComparisonText);
        Assert.False(viewModel.IsDetailsOpen);
        Assert.Null(services.ExportedReport);
        Assert.Equal(1, services.LoadCalls);

        viewModel.Items[1].CompareCommand.Execute(null);
        Assert.Equal(ReferencePrompt, viewModel.ComparisonText);
        viewModel.Items[1].CompareCommand.Execute(null);
        Assert.Equal("Les deux rapports sont identiques : choisissez deux rapports différents.", viewModel.ComparisonText);
        viewModel.Items[0].CompareCommand.Execute(null);
        await viewModel.RefreshAsync();

        Assert.False(viewModel.IsComparisonVisible);
        Assert.Empty(viewModel.ComparisonText);
        viewModel.Items[1].CompareCommand.Execute(null);
        Assert.Equal(ReferencePrompt, viewModel.ComparisonText);
    }

    [Fact]
    public async Task OpenAndExportKeepTheirSelectionWhenOtherReportsAreCompared()
    {
        var selected = new ReportEntry { Kind = ReportKind.QuickScan, Title = "Sélection" };
        var second = new ReportEntry();
        var (viewModel, services) = Create(selected, new ReportEntry(), second);
        await viewModel.RefreshAsync();

        viewModel.Items[0].OpenCommand.Execute(null);
        Assert.True(viewModel.IsDetailsOpen);
        viewModel.CloseDetailsCommand.Execute(null);
        viewModel.Items[1].CompareCommand.Execute(null);
        viewModel.Items[2].CompareCommand.Execute(null);
        Assert.False(viewModel.IsDetailsOpen);
        Assert.Equal("SCAN RAPIDE - Sélection", viewModel.DetailsTitle);
        await viewModel.ExportSelectedCommand.ExecuteAsync(null);
        Assert.Same(selected, services.ExportedReport);
        await viewModel.Items[2].ExportCommand.ExecuteAsync(null);
        Assert.Same(second, services.ExportedReport);
    }

    [Fact]
    public void ViewBindsCardCommandAndComparisonBlock()
    {
        var view = XDocument.Load(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
            "src", "Virgil.App", "Views", "ReportsHistoryView.xaml"));
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var compare = Assert.Single(view.Descendants(wpf + "Button"), button => (string?)button.Attribute("Content") == "COMPARER");
        Assert.Equal("{Binding CompareCommand}", (string?)compare.Attribute("Command"));
        var block = Assert.Single(view.Descendants(wpf + "Border"), border =>
            (string?)border.Attribute("Visibility") == "{Binding IsComparisonVisible, Converter={StaticResource BooleanToVisibility}}");
        Assert.Contains(block.Descendants(wpf + "TextBlock"), text => (string?)text.Attribute("Text") == "{Binding ComparisonText}");
        Assert.Empty(view.Descendants(wpf + "ComboBox"));
    }

    private static (ReportsHistoryViewModel, FakeServices) Create(params ReportEntry[] reports)
    {
        var services = new FakeServices(reports);
        return (new ReportsHistoryViewModel(services, services, services), services);
    }

    private sealed class FakeServices(ReportEntry[] reports) : IReportHistoryService, IReportExportService, IFileSaveDialog
    {
        public int LoadCalls { get; private set; }
        public ReportEntry? ExportedReport { get; private set; }
        public Task<ReportHistoryLoadResult> LoadAsync(CancellationToken cancellationToken)
        {
            LoadCalls++;
            return Task.FromResult(new ReportHistoryLoadResult { Index = new() { Reports = reports, TotalCount = reports.Length } });
        }
        public Task<ReportExportResult> ExportAsync(ReportEntry report, string destinationPath, bool includeTechnicalDetails,
            bool overwriteConfirmed, CancellationToken cancellationToken)
        {
            ExportedReport = report;
            return Task.FromResult(new ReportExportResult { Success = true });
        }
        public string? PickSavePath(string title, string filter, string defaultExt, string fileName) => "rapport.txt";
        public string BuildText(ReportEntry report, bool includeTechnicalDetails) => throw new NotSupportedException();
        public Task<ReportSaveResult> SaveAsync(ReportEntry report, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReportEntry?> GetLatestAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ReportEntry?> GetAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
