using System.Collections.Generic;
using System.Windows;

namespace Virgil.App.Views;

public partial class ManualUpdatesSummaryWindow : Window
{
    public ManualUpdatesSummaryWindow(IReadOnlyList<string> lines)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        DataContext = lines;
    }
}
