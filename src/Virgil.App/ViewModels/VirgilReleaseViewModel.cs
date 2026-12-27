using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Virgil.App.Services;
using Virgil.Core.Processes;
using Virgil.Core.Releases;
using Virgil.Core.Settings;
using Virgil.Infrastructure.Releases;

namespace Virgil.App.ViewModels;

public partial class VirgilReleaseViewModel : ObservableObject, IDisposable
{
    private readonly VirgilReleaseChecker _checker;
    private readonly ISettingsService _settings;
    private readonly IProcessRunner _runner;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IVirgilInstallerDownloader? _downloader;
    private readonly IVirgilUpdateDialog? _dialog;
    private CancellationTokenSource? _downloadCancellation;
    private VirgilInstallerPlan? _installerPlan;
    private const string ReleaseCatalogueUrl = "https://github.com/bassetthomas-design/virgil-2.0/releases";
    private static readonly Uri ReleaseCatalogue = new(ReleaseCatalogueUrl);
    private Uri? _releasePage = ReleaseCatalogue;
    private bool _disposed;
    private bool _started;
    private bool _busy;
    private bool _updating;
    private Task? _installerCompletion;
    public bool IsUpdateInProgress => _updating || _installerCompletion is { IsCompleted: false };

    public string CurrentVersion { get; }
    [ObservableProperty] private string status = "Vérification de Virgil disponible à la demande. Même moi, je vieillis.";
    [ObservableProperty] private string settingsStatus = "";
    [ObservableProperty] private bool checkAtStartup;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsReleasePageOffered)),
        NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    private bool isUpdateOffered;
    public bool IsReleasePageOffered => !IsUpdateOffered;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CancelUpdateDownloadCommand))]
    private bool isDownloading;

    public event EventHandler? CloseRequested;

    public VirgilReleaseViewModel(VirgilReleaseChecker checker, ApplicationVersionService version,
        ISettingsService settings, IProcessRunner runner, IVirgilInstallerDownloader? downloader = null,
        IVirgilUpdateDialog? dialog = null)
    {
        _checker = checker;
        _settings = settings;
        _runner = runner;
        _downloader = downloader;
        _dialog = dialog;
        CurrentVersion = "Virgil " + (version.Current?.Value ?? "— version indisponible");
        checkAtStartup = settings.Current.CheckVirgilUpdatesAtStartup;
    }

    public async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        await CheckAsync(true);
    }

    private bool CanWork() => !_busy && !_disposed;
    private void NotifyWorkCommands()
    { CheckCommand.NotifyCanExecuteChanged(); SavePreferenceCommand.NotifyCanExecuteChanged(); OpenReleaseCommand.NotifyCanExecuteChanged(); InstallUpdateCommand.NotifyCanExecuteChanged(); }

    [RelayCommand(CanExecute = nameof(CanWork))]
    private Task Check() => CheckAsync(false);

    private async Task CheckAsync(bool startup)
    {
        if (!CanWork()) return;
        _busy = true;
        NotifyWorkCommands();
        _releasePage = null;
        _installerPlan = null;
        IsUpdateOffered = false;
        OpenReleaseCommand.NotifyCanExecuteChanged();
        try
        {
            if (!startup) Status = "Vérification en cours… je consulte les nouvelles.";
            var result = await _checker.CheckAsync(startup, _lifetime.Token);
            if (result is null) return;
            Status = result switch
            {
                ReleaseCheckResult.UpToDate => "À jour. Pour une fois, rien à rattraper.",
                ReleaseCheckResult.NewVersion next => $"Nouvelle version disponible : {next.Release.Version.Value} — {next.Release.PublishedAt:dd/MM/yyyy}. Ouvrez la page pour la récupérer vous-même.",
                ReleaseCheckResult.Impossible failure => "Vérification impossible : " + FailureText(failure.Reason),
                _ => "Vérification impossible : réponse invalide."
            };
            if (result is ReleaseCheckResult.NewVersion available)
            {
                _releasePage = available.Release.Page;
                if (_downloader is not null && _dialog is not null)
                    _installerPlan = VirgilInstallerPlan.For(available.Release);
                if (_installerPlan is not null)
                {
                    IsUpdateOffered = true;
                    Status = $"Nouvelle version disponible : {available.Release.Version.Value} — {available.Release.PublishedAt:dd/MM/yyyy}. « Mettre à jour » télécharge l'installateur et vérifie son empreinte SHA-256 avant de vous demander confirmation.";
                }
            }
        }
        finally
        {
            _releasePage ??= ReleaseCatalogue;
            _busy = false;
            NotifyWorkCommands();
        }
    }

    private bool CanInstallUpdate() => CanWork() && IsUpdateOffered;
    private bool CanCancelUpdateDownload() => IsDownloading;

    [RelayCommand(CanExecute = nameof(CanCancelUpdateDownload))]
    private void CancelUpdateDownload() => _downloadCancellation?.Cancel();

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdate()
    {
        if (!CanInstallUpdate() || _installerPlan is not { } plan || _downloader is null || _dialog is null) return;

        var lifetime = _lifetime.Token;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _downloadCancellation = cancellation;
        _busy = true;
        _updating = true;
        try
        {
            IsDownloading = true;
            NotifyWorkCommands();
            var version = plan.Version.Value;
            Status = $"Téléchargement de Virgil {version}…";
            var progress = new Progress<int>(percent =>
            {
                if (IsDownloading && ReferenceEquals(_downloadCancellation, cancellation) && !cancellation.IsCancellationRequested)
                    Status = $"Téléchargement de Virgil {version} : {percent} %";
            });
            VirgilInstallerDownload download;
            try
            {
                download = await _downloader.DownloadAsync(plan, progress, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                Status = CancelledDownload;
                return;
            }
            catch (Exception)
            {
                IsUpdateOffered = false;
                Status = "La mise à jour n'a pas pu être téléchargée. Rien n'a été lancé. La page de release reste disponible.";
                return;
            }
            _downloadCancellation = null;
            IsDownloading = false;

            if (download is VirgilInstallerDownload.Verified verified)
            {
                var installer = verified.Installer;
                var launched = false;
                try
                {
                    if (cancellation.IsCancellationRequested)
                    {
                        Status = CancelledDownload;
                        return;
                    }
                    if (!_dialog.ConfirmInstall(version))
                    {
                        Status = "Installation non lancée : vous avez refusé. Fichier supprimé.";
                        return;
                    }
                    if (lifetime.IsCancellationRequested) return;
                    var matches = await Task.Run(installer.Recheck);
                    if (lifetime.IsCancellationRequested) return;
                    if (!matches)
                    {
                        IsUpdateOffered = false;
                        Status = "Mise à jour refusée : le fichier a changé depuis sa vérification. Fichier supprimé, rien n'a été lancé. La page de release reste disponible.";
                        return;
                    }

                    var elevationRefused = false;
                    try
                    {
                        var launch = await _runner.LaunchAsync(new ProcessLaunchRequest(installer.FilePath, [],
                            UseShellExecute: true) { TrackInstallerLifetime = true }, lifetime);
                        launched = launch.Started;
                        if (launched && launch.InstallerCompletion is { } completion)
                            _installerCompletion = _installerCompletion is { IsCompleted: false } previous
                                ? Task.WhenAll(previous, completion) : completion;
                        elevationRefused = !launched && launch.LaunchError?.Contains("1223", StringComparison.Ordinal) == true;
                    }
                    catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { elevationRefused = true; }
                    catch (Exception) { launched = false; }

                    IsUpdateOffered = false;
                    if (!launched)
                    {
                        Status = elevationRefused
                            ? "Installation annulée : l'autorisation administrateur a été refusée. Virgil reste ouvert."
                            : "Impossible de lancer l'installateur. Fichier supprimé. La page de release reste disponible.";
                        return;
                    }
                }
                finally
                {
                    if (launched) installer.Dispose();
                    else installer.Discard();
                }

                Status = $"Installateur de Virgil {version} lancé. Suivez ses étapes pour terminer la mise à jour.";
                if (!lifetime.IsCancellationRequested && _dialog.ConfirmClose(version))
                    CloseRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (download is VirgilInstallerDownload.Failed failure)
            {
                if (failure.Reason != VirgilInstallerFailure.Cancelled) IsUpdateOffered = false;
                Status = DownloadFailureText(failure.Reason);
            }
        }
        finally
        {
            _downloadCancellation = null;
            _busy = false;
            _updating = false;
            IsDownloading = false;
            NotifyWorkCommands();
        }
    }

    private const string CancelledDownload = "Téléchargement annulé. Fichier supprimé, rien n'a été lancé.";

    private static string DownloadFailureText(VirgilInstallerFailure reason)
    {
        const string fallback = " Rien n'a été lancé. La page de release reste disponible.";
        return reason switch
        {
            VirgilInstallerFailure.Cancelled => CancelledDownload,
            VirgilInstallerFailure.HashMismatch => "Mise à jour refusée : l'empreinte SHA-256 du fichier téléchargé ne correspond pas à celle publiée. Fichier supprimé, rien n'a été lancé. La page de release reste disponible.",
            VirgilInstallerFailure.HostNotAllowed => "Mise à jour refusée : le téléchargement passait par un domaine non autorisé." + fallback,
            VirgilInstallerFailure.ChecksumMissing or VirgilInstallerFailure.ChecksumInvalid => "Mise à jour impossible : empreinte SHA-256 publiée introuvable ou illisible." + fallback,
            _ => "Téléchargement impossible : " + (reason switch
            {
                VirgilInstallerFailure.TooLarge => "fichier plus gros que prévu.",
                VirgilInstallerFailure.TooManyRedirects => "trop de redirections.",
                VirgilInstallerFailure.OfflineOrTimeout => "hors ligne ou délai d'attente dépassé.",
                VirgilInstallerFailure.FileSystemError => "écriture impossible dans le dossier temporaire.",
                _ => "réponse inattendue de GitHub."
            }) + fallback
        };
    }

    public static string FailureText(ReleaseFailure reason) => reason switch
    {
        ReleaseFailure.OfflineOrTimeout => "hors ligne ou délai d'attente dépassé.",
        ReleaseFailure.ApiLimit => "limite de l'API GitHub atteinte (403/429). Réessayez plus tard.",
        ReleaseFailure.InvalidResponse => "réponse ou version invalide.",
        ReleaseFailure.NoPublishedRelease => "aucune release publiée avec un tag valide.",
        ReleaseFailure.Cancelled => "vérification annulée.",
        ReleaseFailure.SettingsUnavailable => "paramètres indisponibles ; horodatage non enregistré.",
        _ => "réponse invalide."
    };

    private bool CanOpenRelease() => CanWork() && _releasePage is { } page && IsAllowedReleasePage(page);

    private static bool IsAllowedReleasePage(Uri page) =>
        GitHubVirgilReleaseSource.IsReleasePage(page)
        || (page.IsAbsoluteUri && string.Equals(page.OriginalString, ReleaseCatalogueUrl, StringComparison.Ordinal));

    [RelayCommand(CanExecute = nameof(CanOpenRelease))]
    private async Task OpenRelease()
    {
        if (!CanWork() || _releasePage is not { } page || !IsAllowedReleasePage(page)) return;
        try
        {
            var result = await _runner.LaunchAsync(new ProcessLaunchRequest(page.AbsoluteUri, [],
                UseShellExecute: true), _lifetime.Token);
            if (!result.Started) Status = "Impossible d'ouvrir la page de release dans le navigateur.";
        }
        catch (Exception) { Status = "Impossible d'ouvrir la page de release dans le navigateur."; }
    }

    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task SavePreference()
    {
        if (!CanWork()) return;
        _busy = true;
        NotifyWorkCommands();
        try
        {
            await _settings.SaveAsync(_settings.Current with { CheckVirgilUpdatesAtStartup = CheckAtStartup }, _lifetime.Token);
            SettingsStatus = CheckAtStartup ? "Vérification au démarrage activée : au plus une fois par 24 h."
                : "Vérification au démarrage désactivée. Le bouton reste disponible.";
        }
        catch (Exception) { SettingsStatus = "Impossible d'enregistrer ce réglage. Le choix précédent reste actif."; CheckAtStartup = _settings.Current.CheckVirgilUpdatesAtStartup; }
        finally { _busy = false; NotifyWorkCommands(); }
    }
    public void Dispose() { if (_disposed) return; _disposed = true; _lifetime.Cancel(); _lifetime.Dispose(); }
}
