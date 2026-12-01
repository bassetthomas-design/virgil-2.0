using System.Net.Http;
using Virgil.Core.Releases;

namespace Virgil.Infrastructure.Releases;

public sealed class GitHubVirgilInstallerDownloader : IVirgilInstallerDownloader
{
    public GitHubVirgilInstallerDownloader(HttpClient client, string directory) { }

    public Task<VirgilInstallerDownload> DownloadAsync(VirgilInstallerPlan plan, IProgress<int>? progress, CancellationToken cancellationToken) =>
        throw new NotSupportedException("U1 : non implémenté.");
}
