using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Virgil.Core.LocalAi;
using static Virgil.Core.LocalAi.LocalAiDownloadFailure;

namespace Virgil.Infrastructure.LocalAi;

public sealed class LocalAiDownloader(HttpClient client, string modelFolder)
{
    // All instances share the partial-file names and the runtime installation on disk.
    private static readonly SemaphoreSlim InstallGate = new(1, 1);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromHours(2);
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
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(DownloadTimeout);
            var token = timeout.Token;

            await InstallGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await EnsureInstalledAsync(artifact, expectedHash, progress, token).ConfigureAwait(false);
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
        var alreadyPresent = false;

        try
        {
            token.ThrowIfCancellationRequested();
            alreadyPresent = isRuntime
                ? File.Exists(Path.Combine(RuntimeDirectory, LocalAiZipExtractor.ServerFileName))
                    && File.Exists(RuntimeMarkerFile) && new FileInfo(RuntimeMarkerFile).Length == artifact.Sha256.Length
                    && await File.ReadAllTextAsync(RuntimeMarkerFile, token).ConfigureAwait(false) == artifact.Sha256
                : await IsModelVerifiedAsync(finalPath, artifact.Bytes, expectedHash, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (alreadyPresent)
                return Completed(artifact, installedPath, alreadyPresent, progress);

            Directory.CreateDirectory(_modelFolder);
            File.Delete(partPath); // Discard any old partial file before opening a new stream.
            var failure = await DownloadVerifiedAsync(artifact, expectedHash, partPath, progress, token).ConfigureAwait(false);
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
            }
            else
            {
                File.Move(partPath, finalPath, overwrite: true);
            }
        }
        finally
        {
            if (!alreadyPresent && Directory.Exists(_modelFolder))
                File.Delete(partPath);
        }

        return Completed(artifact, installedPath, alreadyPresent, progress);
    }

    private async Task<LocalAiDownloadFailure> DownloadVerifiedAsync(LocalAiArtifact artifact, byte[] expectedHash,
        string partPath, IProgress<LocalAiDownloadProgress>? progress, CancellationToken token)
    {
        using var response = await _client.GetAsync(artifact.Source, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } finalAddress && finalAddress.Scheme != Uri.UriSchemeHttps)
            return HostNotAllowed;
        if (response.Content.Headers.ContentLength > artifact.Bytes)
            return SizeMismatch;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = OpenAsyncFile(partPath, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long received = 0;
        var previousPercent = -1;
        ReportDownloadProgress();

        while (true)
        {
            var count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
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
            if (percent == previousPercent)
                return;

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
