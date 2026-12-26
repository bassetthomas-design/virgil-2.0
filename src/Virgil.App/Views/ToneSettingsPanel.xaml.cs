using System.Windows;
using System.Windows.Controls;
using Virgil.App.ViewModels;

namespace Virgil.App.Views;

public partial class ToneSettingsPanel : UserControl
{
    private readonly ToneSettingsViewModel _viewModel;

    public ToneSettingsPanel(ToneSettingsViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    private async void Tone_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tone } choice)
        {
            await _viewModel.SelectToneAsync(tone, choice.IsChecked == true);
        }
    }
}
