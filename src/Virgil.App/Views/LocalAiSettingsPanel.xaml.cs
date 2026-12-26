using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Virgil.App.ViewModels;

namespace Virgil.App.Views;

public partial class LocalAiSettingsPanel : UserControl
{
    private readonly LocalAiViewModel _viewModel;

    public LocalAiSettingsPanel(LocalAiViewModel viewModel, ToneSettingsPanel tonePanel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        if (Content is Border { Child: ScrollViewer { Content: StackPanel content } })
        {
            content.Children.Insert(0, tonePanel);
        }

        DataContext = viewModel;
        viewModel.SetEnabledCommand.CanExecuteChanged += SettingsCommands_CanExecuteChanged;
        viewModel.UpdateModelFolderCommand.CanExecuteChanged += SettingsCommands_CanExecuteChanged;
        UpdateSettingsControls();
    }

    private void SettingsCommands_CanExecuteChanged(object? sender, EventArgs e) => UpdateSettingsControls();

    private void UpdateSettingsControls()
    {
        EnableModule.IsEnabled = _viewModel.SetEnabledCommand.CanExecute(!_viewModel.IsEnabled);
        BrowseButton.IsEnabled = _viewModel.UpdateModelFolderCommand.CanExecute(_viewModel.ModelFolder);
    }

    private async void EnableModule_Click(object sender, RoutedEventArgs e)
    {
        var enabled = EnableModule.IsChecked == true;
        if (_viewModel.SetEnabledCommand.CanExecute(enabled))
        {
            await _viewModel.SetEnabledCommand.ExecuteAsync(enabled);
        }

        EnableModule.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choisissez le dossier du module IA local" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true &&
            _viewModel.UpdateModelFolderCommand.CanExecute(dialog.FolderName))
        {
            await _viewModel.UpdateModelFolderCommand.ExecuteAsync(dialog.FolderName);
        }
    }
}
