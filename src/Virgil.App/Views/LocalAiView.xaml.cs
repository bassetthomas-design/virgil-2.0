using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    public event EventHandler? ReturnHomeRequested;

    private async void View_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            QuestionInput.Focus();
            if (DataContext is LocalAiViewModel viewModel)
                await viewModel.RefreshReportAvailabilityAsync();
        }
    }

    private void QuestionInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            return;

        e.Handled = true;
        if (DataContext is LocalAiViewModel viewModel && viewModel.SendQuestionCommand.CanExecute(null))
            viewModel.SendQuestionCommand.Execute(null);
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void ReturnHome_Click(object sender, RoutedEventArgs e) =>
        ReturnHomeRequested?.Invoke(this, EventArgs.Empty);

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
