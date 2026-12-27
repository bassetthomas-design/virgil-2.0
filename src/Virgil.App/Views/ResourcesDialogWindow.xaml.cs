using System.Windows;

namespace Virgil.App.Views;

public partial class ResourcesDialogWindow : Window
{
    public ResourcesDialogWindow(bool confirmShutdown)
    {
        InitializeComponent();
        if (confirmShutdown)
        {
            Title = "Éteindre le PC ?";
            DialogMessage.Text = "Enregistrez votre travail : le PC va s'éteindre complètement. Au prochain démarrage, la session Windows repartira de zéro.";
        }
        else
        {
            Title = "Mémoire inactive";
            DialogMessage.Text = "La mémoire inactive est un cache géré par Windows. Windows la libère automatiquement quand une application en a besoin. Vous n'avez rien à faire.";
            CancelShutdownButton.Visibility = Visibility.Collapsed;
            ConfirmShutdownButton.Visibility = Visibility.Collapsed;
            CloseMemoryInfoButton.Visibility = Visibility.Visible;
        }

        ContentRendered += (_, _) => (confirmShutdown ? CancelShutdownButton : CloseMemoryInfoButton).Focus();
    }

    private void Confirm(object sender, RoutedEventArgs args) => DialogResult = true;
}
