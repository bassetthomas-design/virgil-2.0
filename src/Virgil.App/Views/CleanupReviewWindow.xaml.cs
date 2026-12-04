using System.Windows;
using System.Windows.Input;

namespace Virgil.App.Views;

public partial class CleanupReviewWindow : Window
{
    public CleanupReviewWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => CleanupReviewNoButton.Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }
}
