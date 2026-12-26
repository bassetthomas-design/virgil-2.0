using CommunityToolkit.Mvvm.Input;
using Virgil.Contracts;

namespace Virgil.App.ViewModels;

public sealed class ReportHistoryItemViewModel
{
    public ReportHistoryItemViewModel(ReportEntry report, string header, Action open, Func<Task> export, Action compare)
    {
        Report = report;
        Header = header;
        OpenCommand = new RelayCommand(open);
        ExportCommand = new AsyncRelayCommand(export);
        CompareCommand = new RelayCommand(compare);
    }

    public string Header { get; }
    public string Title => Report.Title;
    public string Summary => Report.Summary;
    public string StatusLine => $"Statut : {Report.Status}";
    public ReportEntry Report { get; }
    public IRelayCommand OpenCommand { get; }
    public IAsyncRelayCommand ExportCommand { get; }
    public IRelayCommand CompareCommand { get; }
}
