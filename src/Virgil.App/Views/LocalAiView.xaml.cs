using System.Windows;
using System.Windows.Controls;
using Virgil.App.ViewModels;

namespace Virgil.App.Views;

public partial class LocalAiView : UserControl
{
    public LocalAiView(LocalAiViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    public event EventHandler? OpenSettingsRequested;

    private void View_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            QuestionInput.Focus();
        }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void Conversation_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange <= 0)
        {
            return;
        }

        var previousBottom = e.ExtentHeight - e.ExtentHeightChange - e.ViewportHeight;
        if (e.VerticalOffset >= previousBottom - 1)
        {
            ((ScrollViewer)sender).ScrollToEnd();
        }
    }
}
