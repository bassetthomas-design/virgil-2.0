using System.Windows;

namespace Virgil.App.Services;

public sealed class VirgilUpdateDialogService : IVirgilUpdateDialog
{
    public bool ConfirmInstall(string version) => Confirm(
        $"Installer Virgil {version} ?\n\nL'installateur téléchargé depuis la release GitHub a la même empreinte SHA-256 que celle publiée avec cette release.\nIl n'est pas signé : Windows peut afficher « éditeur inconnu » et demander les droits administrateur.\n\nRien ne sera lancé sans votre accord.");

    public bool ConfirmClose(string version) => Confirm(
        $"L'installateur de Virgil {version} est lancé.\n\nFermer Virgil maintenant pour qu'il puisse terminer ?");

    private static bool Confirm(string message)
    {
        const string title = "Mettre à jour Virgil";
        var owner = Application.Current?.MainWindow;
        var answer = owner is null
            ? MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return answer == MessageBoxResult.Yes;
    }
}
