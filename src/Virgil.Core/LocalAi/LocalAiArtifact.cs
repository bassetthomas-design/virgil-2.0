namespace Virgil.Core.LocalAi;

public enum LocalAiArtifactKind
{
    RuntimeArchive,
    Model
}

/// <summary>Describes a downloadable artifact and the integrity checks it must pass.</summary>
/// <param name="Kind">Determines whether to extract the archive or keep the downloaded file.</param>
/// <param name="FileName">The local file name used for the download.</param>
/// <param name="Source">The initial download address.</param>
/// <param name="Bytes">The exact length expected before installation.</param>
/// <param name="Sha256">The expected SHA-256 digest in hexadecimal.</param>
public sealed record LocalAiArtifact(LocalAiArtifactKind Kind, string FileName, Uri Source, long Bytes, string Sha256)
{
    public static LocalAiArtifact Runtime { get; } = new(
        LocalAiArtifactKind.RuntimeArchive,
        LocalAiPins.LlamaArchiveName,
        new Uri(LocalAiPins.LlamaArchiveUrl),
        LocalAiPins.LlamaArchiveBytes,
        LocalAiPins.LlamaArchiveSha256);

    public static LocalAiArtifact Model { get; } = new(
        LocalAiArtifactKind.Model,
        LocalAiPins.ModelFileName,
        new Uri(LocalAiPins.ModelUrl),
        LocalAiPins.ModelBytes,
        LocalAiPins.ModelSha256);
}

public enum LocalAiDownloadPhase
{
    Downloading,
    Verifying,
    Extracting,
    Completed
}

/// <summary>Reports the current phase and byte count against the expected artifact length.</summary>
public sealed record LocalAiDownloadProgress(LocalAiDownloadPhase Phase, long ReceivedBytes, long TotalBytes)
{
    public int Percent => TotalBytes <= 0 ? 0 : (int)Math.Min(100, (decimal)ReceivedBytes * 100 / TotalBytes);
}

public enum LocalAiDownloadFailure
{
    None,
    HostNotAllowed,
    OfflineOrTimeout,
    SizeMismatch,
    HashMismatch,
    UnsafeArchive,
    FileSystemError,
    Cancelled,
    InterruptedResumable
}

/// <summary>Reports whether the artifact is ready and where to find it.</summary>
/// <param name="Failure">The reason the artifact could not be made ready, or None.</param>
/// <param name="AlreadyPresent">Whether verification found an existing installation.</param>
/// <param name="Path">The model file or runtime directory on success.</param>
/// <param name="Message">The user-facing result.</param>
public sealed record LocalAiDownloadResult(LocalAiDownloadFailure Failure, bool AlreadyPresent, string? Path, string Message)
{
    public bool Succeeded => Failure == LocalAiDownloadFailure.None;
}

public static class LocalAiDownloadMessages
{
    public const string Ready =
        "Fichier vérifié et prêt.";

    public const string AlreadyPresent =
        "Fichier déjà présent et vérifié : aucun téléchargement nécessaire.";

    public const string HashMismatch =
        "Le fichier téléchargé ne correspond pas à l’empreinte attendue. Il a été supprimé ; vous pouvez réessayer.";

    public const string SizeMismatch =
        "La taille du fichier téléchargé ne correspond pas à la taille attendue. Il a été supprimé ; vous pouvez réessayer.";

    public const string Cancelled =
        "Téléchargement annulé. La partie déjà téléchargée est conservée pour reprendre plus tard.";

    public const string InterruptedResumable =
        "Connexion interrompue pendant le téléchargement. La partie déjà téléchargée est conservée : cliquez sur « Télécharger et installer » pour reprendre.";

    public const string OfflineOrTimeout =
        "Connexion impossible : vérifiez votre accès à Internet, puis réessayez.";

    public const string UnsafeArchive =
        "L’archive contient un chemin dangereux. Elle a été refusée et rien n’a été extrait.";

    public const string FileSystemError =
        "Écriture impossible dans le dossier choisi. Vérifiez la clé USB ou le disque, puis réessayez.";

    public const string HostNotAllowed =
        "Adresse de téléchargement non autorisée.";
}
