using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Virgil.Core.LocalAi;
using static Virgil.Core.LocalAi.LocalAiDownloadFailure;

namespace Virgil.Infrastructure.LocalAi;

public sealed class LocalAiDownloader(HttpClient client, string modelFolder,
    TimeSpan? inactivityTimeout = null, int maxRetries = 3, Func<int, TimeSpan>? retryDelay = null)
{
    // All instances share the partial-file names and the runtime installation on disk.
    private static readonly SemaphoreSlim InstallGate = new(1, 1);
    private readonly TimeSpan _inactivity = inactivityTimeout ?? TimeSpan.FromSeconds(60);
    private readonly HttpClient _client = client ?? throw new ArgumentNullException(nameof(client));
    private readonly string _modelFolder = modelFolder ?? throw new ArgumentNullException(nameof(modelFolder));

    public string RuntimeDirectory => Path.Combine(_modelFolder, "runtime");
    public string RuntimeMarkerFile => Path.Combine(RuntimeDirectory, ".virgil-runtime.sha256");

    public async Task<LocalAiDownloadResult> EnsureAsync(LocalAiArtifact artifact,
        IProgress<LocalAiDownloadProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(artifact.Source);
        ArgumentNullException.ThrowIfNull(artifact.FileName);
        ArgumentNullException.ThrowIfNull(artifact.Sha256);

        if (!artifact.Source.IsAbsoluteUri || artifact.Source.Scheme != Uri.UriSchemeHttps
            || artifact.Source.Host is not ("github.com" or "huggingface.co"))
            return Failed(HostNotAllowed);
        if (!LocalAiZipExtractor.IsSafeSegment(artifact.FileName)
            || artifact.Kind is not (LocalAiArtifactKind.RuntimeArchive or LocalAiArtifactKind.Model))
            return Failed(FileSystemError);
        if (artifact.Bytes < 0)
            return Failed(SizeMismatch);
        if (artifact.Sha256.Length != 64 || artifact.Sha256.Any(character => !Uri.IsHexDigit(character)))
            return Failed(HashMismatch);

        try
        {
            var expectedHash = Convert.FromHexString(artifact.Sha256);
            await InstallGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await EnsureInstalledAsync(artifact, expectedHash, progress, ct).ConfigureAwait(false);
            }
            finally
            {
                InstallGate.Release();
            }
        }
        catch (OperationCanceledException) { return Failed(ct.IsCancellationRequested ? Cancelled : OfflineOrTimeout); }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException) { return Failed(OfflineOrTimeout); }
        catch (Exception ex) when (ex is not ArgumentNullException) { return Failed(FileSystemError); }
    }

    private async Task<LocalAiDownloadResult> EnsureInstalledAsync(LocalAiArtifact artifact, byte[] expectedHash,
        IProgress<LocalAiDownloadProgress>? progress, CancellationToken token)
    {
        var finalPath = Path.Combine(_modelFolder, artifact.FileName);
        var partPath = finalPath + ".part";
        var isRuntime = artifact.Kind == LocalAiArtifactKind.RuntimeArchive;
        var installedPath = isRuntime ? RuntimeDirectory : finalPath;
        token.ThrowIfCancellationRequested();
        var alreadyPresent = isRuntime
            ? File.Exists(Path.Combine(RuntimeDirectory, LocalAiZipExtractor.ServerFileName))
                && File.Exists(RuntimeMarkerFile) && new FileInfo(RuntimeMarkerFile).Length == artifact.Sha256.Length
                && await File.ReadAllTextAsync(RuntimeMarkerFile, token).ConfigureAwait(false) == artifact.Sha256
            : await IsModelVerifiedAsync(finalPath, artifact.Bytes, expectedHash, progress, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (alreadyPresent)
            return Completed(artifact, installedPath, alreadyPresent, progress);

        Directory.CreateDirectory(_modelFolder);
        var failure = await DownloadVerifiedAsync(artifact, expectedHash, partPath, progress, token).ConfigureAwait(false);
        if (failure is SizeMismatch or HashMismatch)
            File.Delete(partPath);
        if (failure != None)
            return Failed(failure);

        token.ThrowIfCancellationRequested();
        if (isRuntime)
        {
            progress?.Report(new(LocalAiDownloadPhase.Extracting, artifact.Bytes, artifact.Bytes));
            failure = LocalAiZipExtractor.Extract(partPath, RuntimeDirectory, token);
            if (failure == Cancelled)
                token.ThrowIfCancellationRequested();
            if (failure != None)
                return Failed(failure);

            File.WriteAllText(RuntimeMarkerFile, artifact.Sha256);
            File.Delete(partPath);
        }
        else
        {
            File.Move(partPath, finalPath, overwrite: true);
        }

        return Completed(artifact, installedPath, alreadyPresent, progress);
    }

    private async Task<LocalAiDownloadFailure> DownloadVerifiedAsync(LocalAiArtifact artifact, byte[] expectedHash,
        string partPath, IProgress<LocalAiDownloadProgress>? progress, CancellationToken token)
    {
        // Attempt zero is the initial request. Only subsequent requests count as retries.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await TransferVerifiedAsync(artifact, expectedHash, partPath, progress, token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or HttpIOException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                if (attempt >= maxRetries)
                    return File.Exists(partPath) && new FileInfo(partPath).Length > 0
                        ? InterruptedResumable : OfflineOrTimeout;

                var delay = retryDelay?.Invoke(attempt + 1) ?? TimeSpan.FromSeconds(Math.Min(15, 2 * (attempt + 1)));
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
    }

    private async Task<LocalAiDownloadFailure> TransferVerifiedAsync(LocalAiArtifact artifact, byte[] expectedHash,
        string partPath, IProgress<LocalAiDownloadProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var part = new FileInfo(partPath);
        if (part.LinkTarget is not null)
            return FileSystemError;
        if (part.Exists && (part.Length <= 0 || part.Length >= artifact.Bytes))
            part.Delete();

        long received = part.Exists ? part.Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, artifact.Source);
        if (received > 0)
            request.Headers.Range = new(received, null);

        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(_inactivity);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token)
            .ConfigureAwait(false);
        idle.CancelAfter(Timeout.InfiniteTimeSpan);
        if (response.RequestMessage?.RequestUri is { } finalAddress && finalAddress.Scheme != Uri.UriSchemeHttps)
            return HostNotAllowed;
        if (received > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            response.Dispose();
            File.Delete(partPath);
            return await TransferVerifiedAsync(artifact, expectedHash, partPath, progress, token).ConfigureAwait(false);
        }
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        if (response.StatusCode == System.Net.HttpStatusCode.PartialContent)
        {
            var range = headers.ContentRange;
            if (range is null || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase)
                || range.From != received || range.To != artifact.Bytes - 1
                || (range.Length.HasValue && range.Length != artifact.Bytes))
                return SizeMismatch;
        }
        else if (response.StatusCode == System.Net.HttpStatusCode.OK)
            received = 0;
        else
            return SizeMismatch;
        if (headers.ContentLength > artifact.Bytes - received)
            return SizeMismatch;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        if (received > 0)
        {
            await using var prefix = OpenAsyncFile(partPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (prefix.Length != received)
                return SizeMismatch;
            int read;
            while ((read = await prefix.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
                hash.AppendData(buffer, 0, read);
        }

        idle.CancelAfter(_inactivity);
        await using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        idle.CancelAfter(Timeout.InfiniteTimeSpan);
        await using var output = OpenAsyncFile(partPath, received > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.None);
        long lastReport = received;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var previousPercent = -1;
        ReportDownloadProgress();

        while (true)
        {
            idle.CancelAfter(_inactivity);
            int count;
            try
            {
                count = await input.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                // A failed response read is retryable. Local file errors must propagate separately.
                throw new HttpRequestException(null, ex);
            }
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            token.ThrowIfCancellationRequested();
            if (count == 0)
                break;
            if (count > artifact.Bytes - received)
                return SizeMismatch;

            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            received += count;
            ReportDownloadProgress();
        }

        if (received != artifact.Bytes)
            return SizeMismatch;

        progress?.Report(new(LocalAiDownloadPhase.Verifying, received, artifact.Bytes));
        return hash.GetHashAndReset().AsSpan().SequenceEqual(expectedHash) ? None : HashMismatch;

        void ReportDownloadProgress()
        {
            if (progress is null)
                return;

            var update = new LocalAiDownloadProgress(LocalAiDownloadPhase.Downloading, received, artifact.Bytes);
            var percent = update.Percent;
            if (percent == previousPercent && received - lastReport < 524288 && clock.ElapsedMilliseconds < 250)
                return;

            clock.Restart();
            lastReport = received;
            previousPercent = percent;
            progress.Report(update);
        }
    }

    private static async Task<bool> IsModelVerifiedAsync(string path, long bytes, byte[] expectedHash,
        IProgress<LocalAiDownloadProgress>? progress, CancellationToken token)
    {
        if (!File.Exists(path))
            return false;

        await using var file = OpenAsyncFile(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != bytes)
            return false;

        progress?.Report(new(LocalAiDownloadPhase.Verifying, 0, bytes));
        var actualHash = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
        return actualHash.AsSpan().SequenceEqual(expectedHash);
    }

    private static FileStream OpenAsyncFile(string path, FileMode mode, FileAccess access, FileShare share)
        => new(path, mode, access, share, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static LocalAiDownloadResult Completed(LocalAiArtifact artifact, string path, bool alreadyPresent,
        IProgress<LocalAiDownloadProgress>? progress)
    {
        progress?.Report(new(LocalAiDownloadPhase.Completed, artifact.Bytes, artifact.Bytes));
        return new(None, alreadyPresent, path, alreadyPresent ? LocalAiDownloadMessages.AlreadyPresent : LocalAiDownloadMessages.Ready);
    }

    private static LocalAiDownloadResult Failed(LocalAiDownloadFailure failure)
    {
        var message = failure switch
        {
            HostNotAllowed => LocalAiDownloadMessages.HostNotAllowed,
            InterruptedResumable => LocalAiDownloadMessages.InterruptedResumable,
            OfflineOrTimeout => LocalAiDownloadMessages.OfflineOrTimeout,
            SizeMismatch => LocalAiDownloadMessages.SizeMismatch,
            HashMismatch => LocalAiDownloadMessages.HashMismatch,
            UnsafeArchive => LocalAiDownloadMessages.UnsafeArchive,
            Cancelled => LocalAiDownloadMessages.Cancelled,
            _ => LocalAiDownloadMessages.FileSystemError
        };
        return new(failure, false, null, message);
    }
}
