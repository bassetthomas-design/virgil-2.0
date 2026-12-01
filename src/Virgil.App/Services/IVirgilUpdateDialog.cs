namespace Virgil.App.Services;

public interface IVirgilUpdateDialog
{
    bool ConfirmInstall(string version);
    bool ConfirmClose(string version);
}
