using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Virgil.Core.Releases;

namespace Virgil.Infrastructure.Releases;

public sealed class GitHubVirgilInstallerDownloader(HttpClient client, string directory) : IVirgilInstallerDownloader
{
    private readonly string _directory = Path.GetFullPath(directory);

    public async Task<VirgilInstallerDownload> DownloadAsync(VirgilInstallerPlan plan, IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        const string releaseRoot = "https://github.com/bassetthomas-design/virgil-2.0/releases/tag/v";
        if (!Uri.TryCreate(releaseRoot + plan.Version.Value, UriKind.Absolute, out var page))
            return new VirgilInstallerDownload.Failed(VirgilInstallerFailure.HostNotAllowed);
        var expected = VirgilInstallerPlan.For(new VirgilRelease(plan.Version, default, page));
        if (expected is null || plan.FileName != expected.FileName
            || !SameAddress(plan.InstallerUri, expected.InstallerUri)
            || !SameAddress(plan.ChecksumUri, expected.ChecksumUri))
            return new VirgilInstallerDownload.Failed(VirgilInstallerFailure.HostNotAllowed);

        var finalPath = Path.Combine(_directory, plan.FileName);
        var partialPath = finalPath + ".partial";
        bool moved = false;
        bool verified = false;

        try
        {
            Directory.CreateDirectory(_directory);
            foreach (var filter in new[] { "Virgil-*-win-x64-setup.exe", "*.partial" })
            foreach (var file in Directory.EnumerateFiles(_directory, filter))
                Delete(file);

            var hash = await ReadChecksumAsync(plan, cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var token = timeout.Token;
            using var response = await GetAsync(plan.InstallerUri, false, token).ConfigureAwait(false);
            var length = response.Content.Headers.ContentLength;
            if (length > VirgilDownloadPolicy.MaxInstallerBytes)
                throw new DownloadFailure(VirgilInstallerFailure.TooLarge);

            using var incremental = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (var output = new FileStream(partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                var previous = -1;
                if (length is > 0) { progress?.Report(0); previous = 0; }
                while (true)
                {
                    var count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (count == 0) break;
                    total += count;
                    if (total > VirgilDownloadPolicy.MaxInstallerBytes)
                        throw new DownloadFailure(VirgilInstallerFailure.TooLarge);
                    incremental.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    if (length is > 0)
                    {
                        var percent = (int)Math.Min(100, total * 100 / length.Value);
                        if (percent != previous) { progress?.Report(percent); previous = percent; }
                    }
                }
                if (!HashMatches(incremental.GetHashAndReset(), hash))
                    throw new DownloadFailure(VirgilInstallerFailure.HashMismatch);
                if (length.HasValue && previous != 100) progress?.Report(100);
            }

            token.ThrowIfCancellationRequested();
            File.Move(partialPath, finalPath, overwrite: true);
            moved = true;
            var installer = new VerifiedInstaller(plan.Version, finalPath, hash,
                new FileStream(finalPath, FileMode.Open, FileAccess.Read, FileShare.Read));
            verified = true;
            return new VirgilInstallerDownload.Verified(installer);
        }
        catch (OperationCanceledException)
        {
            return new VirgilInstallerDownload.Failed(cancellationToken.IsCancellationRequested
                ? VirgilInstallerFailure.Cancelled : VirgilInstallerFailure.OfflineOrTimeout);
        }
        catch (DownloadFailure failure) { return new VirgilInstallerDownload.Failed(failure.Reason); }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException)
        { return new VirgilInstallerDownload.Failed(VirgilInstallerFailure.OfflineOrTimeout); }
        catch (IOException) { return new VirgilInstallerDownload.Failed(VirgilInstallerFailure.FileSystemError); }
        catch (UnauthorizedAccessException) { return new VirgilInstallerDownload.Failed(VirgilInstallerFailure.FileSystemError); }
        finally
        {
            if (!verified)
            {
                Delete(partialPath);
                if (moved) Delete(finalPath);
            }
        }
    }

    private async Task<string> ReadChecksumAsync(VirgilInstallerPlan plan, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var response = await GetAsync(plan.ChecksumUri, true, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > VirgilDownloadPolicy.MaxChecksumBytes)
            throw new DownloadFailure(VirgilInstallerFailure.ChecksumInvalid);
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[VirgilDownloadPolicy.MaxChecksumBytes + 1];
        var length = await stream.ReadAtLeastAsync(buffer.AsMemory(), buffer.Length, false, token).ConfigureAwait(false);
        if (length == 0) throw new DownloadFailure(VirgilInstallerFailure.ChecksumMissing);
        if (!VirgilDownloadPolicy.TryParseChecksum(Encoding.ASCII.GetString(buffer, 0, length), plan.FileName, out var hash))
            throw new DownloadFailure(VirgilInstallerFailure.ChecksumInvalid);
        return hash;
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, bool checksum, CancellationToken token)
    {
        for (var redirects = 0; ; redirects++)
        {
            if (!VirgilDownloadPolicy.IsAllowed(uri))
                throw new DownloadFailure(VirgilInstallerFailure.HostNotAllowed);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("Virgil");
            request.Headers.Accept.ParseAdd("application/octet-stream");

            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if (checksum && response.StatusCode == HttpStatusCode.NotFound)
                    throw new DownloadFailure(VirgilInstallerFailure.ChecksumMissing);
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)
                    || response.Headers.Location is not { } location
                    || !Uri.TryCreate(uri, location, out var next))
                    throw new DownloadFailure(VirgilInstallerFailure.HttpError);
                if (!VirgilDownloadPolicy.IsAllowed(next))
                    throw new DownloadFailure(VirgilInstallerFailure.HostNotAllowed);
                if (redirects >= VirgilDownloadPolicy.MaxRedirects)
                    throw new DownloadFailure(VirgilInstallerFailure.TooManyRedirects);
                uri = next;
            }
        }
    }

    private static bool SameAddress(Uri candidate, Uri expected) =>
        VirgilDownloadPolicy.IsAllowed(candidate) && candidate.AbsoluteUri.Equals(expected.AbsoluteUri, StringComparison.Ordinal);

    private static bool HashMatches(byte[] computed, string expected) =>
        string.Equals(Convert.ToHexString(computed), expected, StringComparison.OrdinalIgnoreCase);

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class DownloadFailure(VirgilInstallerFailure reason) : Exception
    {
        public VirgilInstallerFailure Reason { get; } = reason;
    }

    private sealed class VerifiedInstaller(SemanticVersion version, string path, string sha256, FileStream stream) : IVerifiedInstaller
    {
        private FileStream? _stream = stream;
        private bool _discarded;
        public SemanticVersion Version { get; } = version;
        public string FilePath { get; } = path;
        public string Sha256 { get; } = sha256;

        public bool Recheck()
        {
            if (_stream is null) return false;
            try
            {
                _stream.Position = 0;
                return HashMatches(SHA256.HashData(_stream), Sha256);
            }
            catch (IOException) { return false; }
        }

        public void Discard()
        {
            if (_discarded) return;
            _discarded = true;
            Dispose();
            Delete(FilePath);
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _stream = null;
        }
    }
}
