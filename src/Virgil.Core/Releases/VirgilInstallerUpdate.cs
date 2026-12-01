namespace Virgil.Core.Releases;

public sealed record VirgilInstallerPlan(SemanticVersion Version, string FileName, Uri InstallerUri, Uri ChecksumUri)
{
    public static VirgilInstallerPlan? For(VirgilRelease release)
    {
        const string root = "/bassetthomas-design/virgil-2.0/releases/";
        var version = release.Version.Value;
        if (version.Length == 0 || !version.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-')
            || !release.Page.IsAbsoluteUri || release.Page.AbsolutePath != root + "tag/v" + version)
            return null;

        var fileName = "Virgil-" + version + "-win-x64-setup.exe";
        var address = "https://github.com" + root + "download/v" + version + "/" + fileName;
        return new(release.Version, fileName, new Uri(address), new Uri(address + ".sha256"));
    }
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

    public static bool IsAllowed(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
        && uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0
        && !uri.GetComponents(UriComponents.StrongAuthority, UriFormat.UriEscaped).Contains('@')
        && AllowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase);
    public static bool TryParseChecksum(string content, string expectedFileName, out string sha256)
    {
        sha256 = "";
        if (System.Text.Encoding.UTF8.GetByteCount(content) > MaxChecksumBytes) return false;
        if (content.EndsWith("\r\n", StringComparison.Ordinal)) content = content[..^2];
        else if (content.EndsWith("\n", StringComparison.Ordinal)) content = content[..^1];

        if (content.Length < 66 || content[64..] != "  " + expectedFileName
            || !content[..64].All(char.IsAsciiHexDigit) || content.Contains('\r') || content.Contains('\n'))
            return false;

        sha256 = content[..64].ToLowerInvariant();
        return true;
    }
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
