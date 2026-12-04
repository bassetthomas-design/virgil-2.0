using System.Windows;

namespace Virgil.App.Views;

public partial class CleanupReviewWindow : Window
{
    public CleanupReviewWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => CleanupReviewNoButton.Focus();
    }
}
