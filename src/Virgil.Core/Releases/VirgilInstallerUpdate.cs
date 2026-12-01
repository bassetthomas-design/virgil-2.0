namespace Virgil.Core.Releases;

public sealed record VirgilInstallerPlan(SemanticVersion Version, string FileName, Uri InstallerUri, Uri ChecksumUri)
{
    public static VirgilInstallerPlan? For(VirgilRelease release) => throw new NotSupportedException("U1 : non implémenté.");
}

public static class VirgilDownloadPolicy
{
    public static readonly IReadOnlyList<string> AllowedHosts = Array.AsReadOnly(new[]
    {
        "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"
    });
    public const int MaxRedirects = 5;
    public const long MaxInstallerBytes = 314_572_800;
    public const int MaxChecksumBytes = 1024;

    public static bool IsAllowed(Uri uri) => throw new NotSupportedException("U1 : non implémenté.");
    public static bool TryParseChecksum(string content, string expectedFileName, out string sha256) =>
        throw new NotSupportedException("U1 : non implémenté.");
}

public enum VirgilInstallerFailure
{
    HostNotAllowed, TooManyRedirects, ChecksumMissing, ChecksumInvalid, HashMismatch,
    TooLarge, HttpError, OfflineOrTimeout, Cancelled, FileSystemError
}

public interface IVerifiedInstaller : IDisposable
{
    SemanticVersion Version { get; }
    string FilePath { get; }
    string Sha256 { get; }
    bool Recheck();
    void Discard();
}

public abstract record VirgilInstallerDownload
{
    private VirgilInstallerDownload() { }
    public sealed record Verified(IVerifiedInstaller Installer) : VirgilInstallerDownload;
    public sealed record Failed(VirgilInstallerFailure Reason) : VirgilInstallerDownload;
}

public interface IVirgilInstallerDownloader
{
    Task<VirgilInstallerDownload> DownloadAsync(VirgilInstallerPlan plan, IProgress<int>? progress, CancellationToken cancellationToken);
}
