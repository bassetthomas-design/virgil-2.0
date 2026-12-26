namespace Virgil.Core.LocalAi;

/// <summary>Messages and question limit shared by the coordinator and its presentation.</summary>
public static class LocalAiCoordinatorMessages
{
    public const int MaxQuestionLength = 1_000;

    public const string ConsentRequired =
        "Confirmez d’abord le téléchargement pour autoriser l’accès à Internet.";

    public const string QuestionTooLong =
        "Votre question dépasse la limite de 1 000 caractères. Veuillez la raccourcir.";

    public const string ModuleDisabled =
        "Le module IA local est désactivé. Activez-le dans les réglages pour interroger Virgil.";

    public const string DownloadReady =
        "Le module IA local est installé et prêt.";

    public const string DownloadCancelled =
        LocalAiDownloadMessages.Cancelled;

    public const string UninstallFreedSpace = "Module IA supprimé. Place libérée : {0}";
    public const string UninstallComplete = "Module IA supprimé.";
    public const string UninstallFolderMissing =
        "Le dossier du module IA est introuvable. Le module est désactivé, mais les fichiers n’ont pas pu être supprimés. Vérifiez que la clé USB ou le disque est bien branché.";
    public const string UninstallFailed =
        "Certains fichiers du module IA n’ont pas pu être supprimés. Le module est désactivé.";

    public const string VerifyingArtifact = "Vérification de l’empreinte SHA-256 en cours…";
    public const string InstallRequiredBeforeEnable =
        "Téléchargez d’abord le moteur et le modèle (étape 3) avant d’activer le module IA local.";
    public const string OpenFolderUnavailable = "Le dossier n’existe pas encore sur ce lecteur.";
    public const string OpenFolderFailed = "Impossible d’ouvrir le dossier dans l’Explorateur Windows.";

    public const string DownloadingRuntime =
        "Téléchargement du moteur local en cours…";

    public const string DownloadingModel =
        "Téléchargement du modèle local en cours…";

    public const string StartingServer =
        "Démarrage du moteur IA local…";

    public const string ServerStopped =
        "Le moteur IA local est arrêté.";

    public const string EngineRunning = "Moteur IA en mémoire";
    public const string EngineSleeping = "Moteur IA en veille";
    public const string EngineStoppedManually =
        "Moteur IA arrêté. Le module reste activé et la conversation est conservée.";

    public const string FolderMissing =
        "Le dossier du modèle est introuvable. Vérifiez que la clé USB ou le disque est bien branché.";

    public const string ReportsUnreadable =
        "L’historique des rapports est illisible. Virgil ne peut pas répondre à partir de vos rapports pour le moment.";
}

/// <summary>A turn displayed in the local conversation.</summary>
public sealed record LocalAiChatTurn(bool IsUser, string Text, DateTimeOffset TimestampUtc);

/// <summary>The available reports and whether an empty history could be read.</summary>
public sealed record LocalAiReportAvailability(int ReportCount, bool HistoryUnreadable);

/// <summary>The saved settings, current precheck and observed installation and server state.</summary>
public sealed record LocalAiStateSnapshot(
    bool Enabled,
    string ModelFolder,
    LocalAiPrecheckResult Precheck,
    bool IsRuntimeInstalled,
    bool IsModelInstalled,
    bool IsServerRunning,
    string? DriveRoot = null,
    bool IsRemovableDrive = false,
    string? FileSystem = null,
    long? FreeBytes = null,
    bool IsDefaultFolder = false);

public sealed record LocalAiUninstallResult(
    bool Succeeded, int DeletedFiles, long FreedBytes, string Message, LocalAiStateSnapshot Snapshot);

/// <summary>Reads the storage and memory facts used by the local AI precheck.</summary>
public interface ILocalAiStorageProbe
{
    LocalAiStorageFacts Read(string folder);
}

/// <summary>Owns one runtime session and submits prepared questions to it.</summary>
public interface ILocalAiRuntimeSession : ILocalAiChatBackend, IAsyncDisposable
{
    bool IsRunning { get; }

    Task<LocalAiServerFailure> StartAsync(CancellationToken ct);

    Task StopAsync(CancellationToken ct);
}

/// <summary>Coordinates the local AI settings, installation and read-only report assistant.</summary>
public interface ILocalAiCoordinator : IAsyncDisposable
{
    bool IsServerRunning { get; }

    event EventHandler? ServerStateChanged;

    LocalAiStateSnapshot GetSnapshot();

    Task<LocalAiStateSnapshot> SetEnabledAsync(bool enabled, CancellationToken ct);

    /// <summary>Changes the model directory. A null value selects the default.</summary>
    Task<LocalAiStateSnapshot> SetModelFolderAsync(string? folder, CancellationToken ct);

    /// <summary>Installs the runtime and model after explicit consent for this request.</summary>
    Task<LocalAiDownloadResult> InstallAsync(bool explicitDownloadConsent,
        IProgress<LocalAiDownloadProgress>? progress, CancellationToken ct);

    Task<LocalAiUninstallResult> UninstallAsync(CancellationToken ct);

    Task<LocalAiAssistantReply> AskAsync(string question, CancellationToken ct);

    /// <summary>Forgets the exchanges retained for the model.</summary>
    void ClearConversation();

    /// <summary>Reads report availability without starting the local runtime.</summary>
    Task<LocalAiReportAvailability> GetReportAvailabilityAsync(CancellationToken ct);

    Task StopServerAsync(CancellationToken ct);
}
