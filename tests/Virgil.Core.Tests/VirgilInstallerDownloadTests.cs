using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Virgil.Core.Releases;
using Virgil.Infrastructure.Releases;
using Xunit;

namespace Virgil.Tests;

public sealed class VirgilInstallerDownloadTests : IDisposable
{
    private const string Root = "https://github.com/bassetthomas-design/virgil-2.0/releases/";
    private const string Version = "2.0.0-alpha.12";
    private const string Name = "Virgil-2.0.0-alpha.12-win-x64-setup.exe";
    private const string Asset = Root + "download/v" + Version + "/" + Name;
    private static readonly VirgilInstallerPlan Plan = new(SemanticVersion.Parse(Version)!, Name, new(Asset), new(Asset + ".sha256"));
    private static readonly byte[] Bytes = [1, 2, 3];
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
    private readonly string _parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private string DirectoryPath => Path.Combine(_parent, "updates");

    public void Dispose()
    {
        if (Directory.Exists(_parent)) Directory.Delete(_parent, true);
    }

    [Fact]
    public void Plan_targets_only_the_release_assets_of_the_detected_tag()
    {
        var release = new VirgilRelease(Plan.Version, DateTimeOffset.UnixEpoch, new(Root + "tag/v" + Version));
        Assert.Equal(Plan, VirgilInstallerPlan.For(release));
        Assert.Null(VirgilInstallerPlan.For(release with { Page = new(Root + "tag/v1.0.0") }));
        Assert.Null(VirgilInstallerPlan.For(release with { Page = new(Root + "tag/" + Version) }));
    }

    [Theory]
    [InlineData("https://github.com/x", true)]
    [InlineData("https://objects.githubusercontent.com/x", true)]
    [InlineData("https://release-assets.githubusercontent.com/x?sig=1", true)]
    [InlineData("https://GitHub.com/x", true)]
    [InlineData("https://ＧitHub.com/x", false)]
    [InlineData("https://@github.com/x", false)]
    [InlineData("http://github.com/x", false)]
    [InlineData("https://github.com:8443/x", false)]
    [InlineData("https://user@github.com/x", false)]
    [InlineData("https://evil.example/x", false)]
    [InlineData("https://github.com.evil.example/x", false)]
    [InlineData("https://evilgithub.com/x", false)]
    [InlineData("https://api.github.com/x", false)]
    [InlineData("https://140.82.121.4/x", false)]
    [InlineData("ftp://github.com/x", false)]
    public void Download_policy_accepts_only_https_listed_hosts(string uri, bool allowed) =>
        Assert.Equal(allowed, VirgilDownloadPolicy.IsAllowed(new(uri)));

    public static IEnumerable<object[]> Checksums()
    {
        foreach (var suffix in new[] { "", "\n", "\r\n" }) yield return [Hash + "  " + Name + suffix, true];
        yield return [Hash.ToUpperInvariant() + "  " + Name, true];
        yield return [Hash + "  autre.exe", false];
        yield return [Hash + " " + Name, false];
        yield return [Hash[1..] + "  " + Name, false];
        yield return [Hash + "0  " + Name, false];
        yield return [Hash + "  " + Name + "\n\n", false];
        yield return ["", false];
        yield return [new string('a', 1025), false];
    }

    [Theory]
    [MemberData(nameof(Checksums))]
    public void Checksum_file_must_name_the_expected_installer(string content, bool expected)
    {
        Assert.Equal(expected, VirgilDownloadPolicy.TryParseChecksum(content, Name, out var checksum));
        if (expected) Assert.Equal(Hash, checksum);
    }

    [Fact]
    public async Task Matching_hash_returns_a_locked_verified_installer()
    {
        using var handler = new Handler((uri, _) => uri == Plan.ChecksumUri ? Checksum() : Installer());
        var installer = Assert.IsType<VirgilInstallerDownload.Verified>(await Download(handler)).Installer;
        using (installer)
        {
            Assert.Equal(Path.Combine(DirectoryPath, Name), installer.FilePath);
            Assert.Equal(Hash, installer.Sha256);
            Assert.True(installer.Recheck());
            Assert.Equal(new[] { Plan.ChecksumUri, Plan.InstallerUri }, handler.Requests);
            Assert.False(handler.HasCredentials);
        }
        Assert.Equal(installer.FilePath, Assert.Single(Directory.GetFiles(DirectoryPath)));
    }

    [Fact]
    public async Task Wrong_hash_deletes_the_file_and_fails()
    {
        using var handler = new Handler((uri, _) => uri == Plan.ChecksumUri ? Checksum(new string('0', 64)) : Installer());
        await Reject(handler, VirgilInstallerFailure.HashMismatch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Redirect_to_unlisted_host_fails_without_contacting_it(bool checksum)
    {
        using var handler = new Handler((uri, _) => !checksum && uri == Plan.ChecksumUri
            ? Checksum() : Redirect("https://evil.example/setup.exe"));
        await Reject(handler, VirgilInstallerFailure.HostNotAllowed);
        Assert.Equal(checksum ? [Plan.ChecksumUri] : new[] { Plan.ChecksumUri, Plan.InstallerUri }, handler.Requests);
    }

    [Fact]
    public async Task Redirects_to_release_assets_host_are_followed_hop_by_hop()
    {
        var relative = new Uri(Plan.InstallerUri, "asset");
        var target = new Uri("https://release-assets.githubusercontent.com/asset?sig=x");
        using var handler = new Handler((uri, _) => uri == Plan.ChecksumUri ? Checksum() :
            uri == Plan.InstallerUri ? Redirect("asset") : uri == relative ? Redirect(target.AbsoluteUri) : Installer());
        using (Assert.IsType<VirgilInstallerDownload.Verified>(await Download(handler)).Installer)
            Assert.Equal(new[] { Plan.ChecksumUri, Plan.InstallerUri, relative, target }, handler.Requests);
        using var looping = new Handler((uri, _) => uri == Plan.ChecksumUri ? Checksum() : Redirect("asset"));
        await Reject(looping, VirgilInstallerFailure.TooManyRedirects);
        Assert.Equal(7, looping.Requests.Count);
    }

    [Theory]
    [InlineData(true, VirgilInstallerFailure.ChecksumMissing)]
    [InlineData(false, VirgilInstallerFailure.ChecksumInvalid)]
    public async Task Missing_or_invalid_checksum_never_requests_the_installer(bool missing, VirgilInstallerFailure reason)
    {
        using var handler = new Handler((_, _) => missing ? new(HttpStatusCode.NotFound) : Text("illisible"));
        await Reject(handler, reason);
        Assert.Equal(Plan.ChecksumUri, Assert.Single(handler.Requests));
    }

    [Fact]
    public async Task Cancellation_during_download_deletes_the_partial_file()
    {
        using var cancellation = new CancellationTokenSource();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new Handler((uri, _) => uri == Plan.ChecksumUri ? Checksum() :
            new(HttpStatusCode.OK) { Content = new StreamContent(new PausingStream(blocked)) });
        var download = Download(handler, cancellation.Token);
        var reached = await Task.WhenAny(blocked.Task, download, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(reached == blocked.Task, $"Attendu : lecture bloquée après le premier bloc. Observé : téléchargement {download.Status}.");
        cancellation.Cancel();
        var finished = await Task.WhenAny(download, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(finished == download, $"Attendu : annulation terminée sous cinq secondes. Observé : {download.Status}.");
        Assert.Equal(new VirgilInstallerDownload.Failed(VirgilInstallerFailure.Cancelled), await download);
        Assert.Empty(Directory.GetFiles(DirectoryPath));
    }

    [Theory]
    [InlineData(VirgilInstallerFailure.TooLarge)]
    [InlineData(VirgilInstallerFailure.HttpError)]
    [InlineData(VirgilInstallerFailure.OfflineOrTimeout)]
    public async Task Oversized_or_failed_responses_write_nothing(VirgilInstallerFailure reason)
    {
        using var handler = new Handler((uri, _) =>
        {
            if (uri == Plan.ChecksumUri) return Checksum();
            if (reason == VirgilInstallerFailure.HttpError) return new(HttpStatusCode.InternalServerError);
            if (reason == VirgilInstallerFailure.OfflineOrTimeout) throw new HttpRequestException();
            var response = Installer();
            response.Content.Headers.ContentLength = VirgilDownloadPolicy.MaxInstallerBytes + 1;
            return response;
        });
        await Reject(handler, reason);
    }

    [Fact]
    public async Task Previous_leftovers_are_cleaned_only_inside_the_updates_directory()
    {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(Path.Combine(DirectoryPath, "Virgil-1.0.0-win-x64-setup.exe"), "");
        File.WriteAllText(Path.Combine(DirectoryPath, "x.partial"), "");
        var keep = Path.Combine(DirectoryPath, "garder.txt");
        var outside = Path.Combine(_parent, "x.partial");
        File.WriteAllText(keep, "");
        File.WriteAllText(outside, "");
        using var handler = new Handler((_, _) => new(HttpStatusCode.NotFound));
        Assert.Equal(new VirgilInstallerDownload.Failed(VirgilInstallerFailure.ChecksumMissing), await Download(handler));
        Assert.Equal(keep, Assert.Single(Directory.GetFiles(DirectoryPath)));
        Assert.True(File.Exists(outside));
    }

    [Fact, Trait("Category", "Windows")]
    public async Task Verified_installer_is_locked_against_writes_until_disposed_or_discarded()
    {
        using var handler = new Handler((uri, _) => uri == Plan.ChecksumUri ? Checksum() : Installer());
        using var installer = Assert.IsType<VirgilInstallerDownload.Verified>(await Download(handler)).Installer;
        Assert.Throws<IOException>(() => { using var writer = File.OpenWrite(installer.FilePath); });
        installer.Discard();
        installer.Discard();
        installer.Dispose();
        Assert.False(File.Exists(installer.FilePath));
    }

    private async Task<VirgilInstallerDownload> Download(Handler handler, CancellationToken token = default)
    {
        using var client = new HttpClient(handler, disposeHandler: false);
        return await new GitHubVirgilInstallerDownloader(client, DirectoryPath).DownloadAsync(Plan, null, token);
    }

    private async Task Reject(Handler handler, VirgilInstallerFailure reason)
    {
        Assert.Equal(new VirgilInstallerDownload.Failed(reason), await Download(handler));
        Assert.Empty(Directory.GetFiles(DirectoryPath));
    }

    private static HttpResponseMessage Checksum(string? hash = null) => Text((hash ?? Hash) + "  " + Name + "\r\n");
    private static HttpResponseMessage Text(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value) };
    private static HttpResponseMessage Installer() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Bytes) };
    private static HttpResponseMessage Redirect(string target) => new(HttpStatusCode.Redirect)
    {
        Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) }
    };

    private sealed class Handler(Func<Uri, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public bool HasCredentials { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            HasCredentials |= request.Headers.Contains("Authorization") || request.Headers.Contains("Cookie");
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("Virgil", request.Headers.UserAgent.ToString());
            Assert.Equal("application/octet-stream", request.Headers.Accept.ToString());
            return Task.FromResult(respond(request.RequestUri!, cancellationToken));
        }
    }

    private sealed class PausingStream(TaskCompletionSource blocked) : MemoryStream
    {
        private bool _delivered;
        public override bool CanSeek => false;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_delivered)
            {
                _delivered = true;
                buffer.Span[0] = 1;
                return 1;
            }
            blocked.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
