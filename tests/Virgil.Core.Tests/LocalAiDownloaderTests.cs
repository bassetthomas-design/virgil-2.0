using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Virgil.Core.LocalAi;
using Virgil.Infrastructure.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiDownloaderTests : IDisposable
{
    private static readonly byte[] ModelBytes = [11, 22, 33, 44];
    private readonly string _folder = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), $"virgil-local-ai-{Guid.NewGuid():N}")).FullName;

    [Fact]
    public async Task DownloadsAndVerifiesModelWithProgress()
    {
        var artifact = Model(ModelBytes);
        var progress = new ProgressLog();
        using var client = Respond(() => Ok(ModelBytes), out _);

        var result = await Downloader(client).EnsureAsync(artifact, progress, default);

        Assert.Equal(new LocalAiDownloadResult(LocalAiDownloadFailure.None, false,
            Path.Combine(_folder, artifact.FileName), LocalAiDownloadMessages.Ready), result);
        Assert.Equal(ModelBytes, File.ReadAllBytes(result.Path!));
        Assert.Single(Directory.GetFileSystemEntries(_folder));
        var percentages = progress.Updates.Where(update => update.Phase == LocalAiDownloadPhase.Downloading)
            .Select(update => update.Percent).ToArray();
        Assert.Equal(new[] { 0, 100 }, percentages);
        Assert.Equal(LocalAiDownloadPhase.Verifying, progress.Updates[^2].Phase);
        Assert.Equal(new(LocalAiDownloadPhase.Completed, artifact.Bytes, artifact.Bytes), progress.Updates[^1]);
    }

    [Fact]
    public async Task ModelHashMismatchLeavesNoFiles()
    {
        var artifact = Model([44, 33, 22, 11]);
        using var client = Respond(() => Ok(ModelBytes), out _);

        AssertFailure(LocalAiDownloadFailure.HashMismatch, LocalAiDownloadMessages.HashMismatch,
            await Downloader(client).EnsureAsync(artifact, null, default));
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
    }

    [Theory]
    [InlineData(2, 4, 4)]
    [InlineData(4, 2, 3)]
    [InlineData(2, 2, 3)]
    public async Task RejectsWrongLength(long expectedBytes, long reportedBytes, int actualBytes)
    {
        var artifact = Model(ModelBytes) with { Bytes = expectedBytes };
        using var client = Respond(() =>
        {
            var response = Ok(ModelBytes[..actualBytes]);
            response.Content.Headers.ContentLength = reportedBytes;
            return response;
        }, out _);

        AssertFailure(LocalAiDownloadFailure.SizeMismatch, LocalAiDownloadMessages.SizeMismatch,
            await Downloader(client).EnsureAsync(artifact, null, default));
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public async Task RuntimeHashMismatchIsRejectedBeforeExtraction()
    {
        var bytes = InMemoryRuntime();
        var progress = new ProgressLog();
        using var client = Respond(() => Ok(bytes), out _);
        var artifact = Runtime(bytes) with { Sha256 = Digest(ModelBytes) };

        AssertFailure(LocalAiDownloadFailure.HashMismatch, LocalAiDownloadMessages.HashMismatch,
            await Downloader(client).EnsureAsync(artifact, progress, default));
        Assert.DoesNotContain(progress.Updates, update => update.Phase == LocalAiDownloadPhase.Extracting);
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public async Task InstallsVerifiedRuntimeAndRecordsItsDigest()
    {
        var bytes = InMemoryRuntime();
        var artifact = Runtime(bytes);
        var progress = new ProgressLog();
        using var client = Respond(() => Ok(bytes), out _);
        var downloader = Downloader(client);

        var result = await downloader.EnsureAsync(artifact, progress, default);

        Assert.Equal(new LocalAiDownloadResult(LocalAiDownloadFailure.None, false, downloader.RuntimeDirectory,
            LocalAiDownloadMessages.Ready), result);
        Assert.Equal("server", File.ReadAllText(Path.Combine(downloader.RuntimeDirectory, "llama-server.exe")));
        Assert.Equal("support", File.ReadAllText(Path.Combine(downloader.RuntimeDirectory, "lib", "support.txt")));
        Assert.Equal(artifact.Sha256, File.ReadAllText(downloader.RuntimeMarkerFile));
        Assert.Equal(downloader.RuntimeDirectory, Assert.Single(Directory.GetFileSystemEntries(_folder)));
        Assert.Equal(new[] { LocalAiDownloadPhase.Verifying, LocalAiDownloadPhase.Extracting, LocalAiDownloadPhase.Completed },
            progress.Updates.TakeLast(3).Select(update => update.Phase));
    }

    [Fact]
    public async Task CancellationKeepsPrefixForNextCall()
    {
        using var stop = new CancellationTokenSource();
        using var client = Respond(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new CancellingStream(ModelBytes, stop))
        }, out _);
        var progress = new ProgressLog();

        AssertFailure(LocalAiDownloadFailure.Cancelled, LocalAiDownloadMessages.Cancelled,
            await Downloader(client).EnsureAsync(Model(ModelBytes), progress, stop.Token));
        Assert.Contains(progress.Updates, update => update.Phase == LocalAiDownloadPhase.Downloading
            && update.ReceivedBytes == 1);
        Assert.Equal(ModelBytes[..1], File.ReadAllBytes(Part));
        using var next = Respond(Partial, out var handler);
        Assert.True((await Downloader(next).EnsureAsync(Model(ModelBytes), null, default)).Succeeded);
        Assert.Equal(["bytes=1-"], handler.Ranges);
        Assert.False(File.Exists(Part));
    }

    private string Part => Path.Combine(_folder, "model.gguf.part");

    private static HttpResponseMessage Partial()
    {
        var response = Ok(ModelBytes[1..]);
        response.StatusCode = HttpStatusCode.PartialContent;
        response.Content.Headers.ContentRange = new(1, 3, 4);
        return response;
    }

    [Fact]
    public async Task ResumesAfterBrokenStreamAndVerifiesWholeDigest()
    {
        var calls = 0;
        using var client = Respond(() => ++calls == 1
            ? new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) }
            : Partial(), out var handler);
        var result = await Downloader(client).EnsureAsync(Model(ModelBytes), null, default);
        Assert.True(result.Succeeded);
        Assert.Equal([null, "bytes=1-"], handler.Ranges);
        Assert.Equal(ModelBytes, File.ReadAllBytes(Path.Combine(_folder, "model.gguf")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestartsWhenRangeIgnoredOrRejected(bool rejected)
    {
        File.WriteAllBytes(Part, [0]);
        var calls = 0;
        using var client = Respond(() => rejected && ++calls == 1
            ? new(HttpStatusCode.RequestedRangeNotSatisfiable) : Ok(ModelBytes), out var handler);
        Assert.True((await Downloader(client).EnsureAsync(Model(ModelBytes), null, default)).Succeeded);
        Assert.Equal(rejected ? new string?[] { "bytes=1-", null } : ["bytes=1-"], handler.Ranges);
    }

    [Fact]
    public async Task RejectsMisalignedRange()
    {
        File.WriteAllBytes(Part, ModelBytes[..2]);
        using var client = Respond(Partial, out _);
        var result = await Downloader(client).EnsureAsync(Model(ModelBytes), null, default);
        Assert.Equal(LocalAiDownloadFailure.SizeMismatch, result.Failure);
        Assert.False(File.Exists(Part));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThreeRetriesKeepPrefixAfterInactivityOrNetworkFailure(bool stall)
    {
        File.WriteAllBytes(Part, ModelBytes[..1]);
        using var client = Respond(() =>
        {
            if (!stall) throw new HttpRequestException();
            var response = Partial();
            response.Content = new StreamContent(new PacedStream(Timeout.Infinite));
            response.Content.Headers.ContentRange = new(1, 3, 4);
            response.Content.Headers.ContentLength = 3;
            return response;
        }, out var handler);
        var downloader = new LocalAiDownloader(client, _folder, TimeSpan.FromMilliseconds(50),
            retryDelay: _ => TimeSpan.Zero);
        AssertFailure(LocalAiDownloadFailure.InterruptedResumable, LocalAiDownloadMessages.InterruptedResumable,
            await downloader.EnsureAsync(Model(ModelBytes), null, default).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(4, handler.Calls);
        Assert.All(handler.Ranges, range => Assert.Equal("bytes=1-", range));
        Assert.Equal(ModelBytes[..1], File.ReadAllBytes(Part));
    }

    [Fact]
    public async Task RegularBytesCanExceedInactivityPeriod()
    {
        using var client = Respond(() => new(HttpStatusCode.OK)
            { Content = new StreamContent(new PacedStream(100)) }, out _);
        var downloader = new LocalAiDownloader(client, _folder, TimeSpan.FromMilliseconds(350), maxRetries: 0);
        Assert.True((await downloader.EnsureAsync(Model(ModelBytes), null, default)).Succeeded);
    }

    [Fact]
    public async Task HeaderTimeoutWithoutPrefixExhaustsRetriesOffline()
    {
        var handler = new StalledHeaders();
        using var client = new HttpClient(handler);
        var downloader = new LocalAiDownloader(client, _folder, TimeSpan.FromMilliseconds(50),
            maxRetries: 1, retryDelay: _ => TimeSpan.Zero);
        AssertFailure(LocalAiDownloadFailure.OfflineOrTimeout, LocalAiDownloadMessages.OfflineOrTimeout,
            await downloader.EnsureAsync(Model(ModelBytes), null, default).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, handler.Calls);
        Assert.False(File.Exists(Part));
    }

    private sealed class StalledHeaders : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }

    private sealed class PacedStream(int delay) : MemoryStream(ModelBytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(delay, cancellationToken);
            return await base.ReadAsync(buffer[..1], cancellationToken);
        }
    }

    private sealed class BrokenStream() : MemoryStream(ModelBytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Position == 0 ? base.ReadAsync(buffer[..1], cancellationToken)
                : throw new HttpIOException(HttpRequestError.ResponseEnded);

    }

    [Fact]
    public async Task ValidExistingModelIsVerifiedWithoutHttp()
    {
        var artifact = Model(ModelBytes);
        var path = Path.Combine(_folder, artifact.FileName);
        File.WriteAllBytes(path, ModelBytes);
        var progress = new ProgressLog();
        using var client = Respond(() => Ok(ModelBytes), out var handler);

        var result = await Downloader(client).EnsureAsync(artifact, progress, default);

        Assert.Equal(new LocalAiDownloadResult(LocalAiDownloadFailure.None, true, path,
            LocalAiDownloadMessages.AlreadyPresent), result);
        Assert.Equal(LocalAiDownloadPhase.Verifying, progress.Updates[0].Phase);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ExistingRuntimeWithMatchingMarkerIsReusedWithoutHttp()
    {
        var artifact = Runtime(InMemoryRuntime());
        using var client = Respond(() => Ok([]), out var handler);
        var downloader = Downloader(client);
        Directory.CreateDirectory(downloader.RuntimeDirectory);
        File.WriteAllText(Path.Combine(downloader.RuntimeDirectory, "llama-server.exe"), "server");
        File.WriteAllText(downloader.RuntimeMarkerFile, artifact.Sha256);

        var result = await downloader.EnsureAsync(artifact, null, default);

        Assert.Equal(new LocalAiDownloadResult(LocalAiDownloadFailure.None, true, downloader.RuntimeDirectory,
            LocalAiDownloadMessages.AlreadyPresent), result);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task SameSizeCorruptModelIsReplaced()
    {
        var artifact = Model(ModelBytes);
        var path = Path.Combine(_folder, artifact.FileName);
        File.WriteAllBytes(path, [44, 33, 22, 11]);
        using var client = Respond(() => Ok(ModelBytes), out var handler);

        var result = await Downloader(client).EnsureAsync(artifact, null, default);

        Assert.Equal(new LocalAiDownloadResult(LocalAiDownloadFailure.None, false, path,
            LocalAiDownloadMessages.Ready), result);
        Assert.Equal(ModelBytes, File.ReadAllBytes(path));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("http://github.com/model")]
    [InlineData("https://example.test/model")]
    [InlineData("https://assets.github.com/model")]
    public async Task RejectsDisallowedAddressesWithoutHttp(string address)
    {
        using var client = Respond(() => Ok(ModelBytes), out var handler);
        var artifact = Model(ModelBytes) with { Source = new Uri(address) };

        AssertFailure(LocalAiDownloadFailure.HostNotAllowed, LocalAiDownloadMessages.HostNotAllowed,
            await Downloader(client).EnsureAsync(artifact, null, default));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task HttpNotFoundLeavesNoPartialFile()
    {
        using var client = Respond(() => new HttpResponseMessage(HttpStatusCode.NotFound), out _);
        AssertFailure(LocalAiDownloadFailure.OfflineOrTimeout, LocalAiDownloadMessages.OfflineOrTimeout,
            await Downloader(client).EnsureAsync(Model(ModelBytes), null, default));
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void DescriptorsUsePinnedValues()
    {
        Assert.Equal(new LocalAiArtifact(LocalAiArtifactKind.RuntimeArchive, LocalAiPins.LlamaArchiveName,
            new Uri(LocalAiPins.LlamaArchiveUrl), LocalAiPins.LlamaArchiveBytes, LocalAiPins.LlamaArchiveSha256),
            LocalAiArtifact.Runtime);
        Assert.Equal(new LocalAiArtifact(LocalAiArtifactKind.Model, LocalAiPins.ModelFileName, new Uri(LocalAiPins.ModelUrl),
            LocalAiPins.ModelBytes, LocalAiPins.ModelSha256), LocalAiArtifact.Model);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private LocalAiDownloader Downloader(HttpClient client) => new(client, _folder, retryDelay: _ => TimeSpan.Zero);
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static LocalAiArtifact Model(byte[] bytes) => new(LocalAiArtifactKind.Model, "model.gguf",
        new Uri("https://huggingface.co/example/model.gguf"), bytes.LongLength, Digest(bytes));
    private static LocalAiArtifact Runtime(byte[] bytes) => new(LocalAiArtifactKind.RuntimeArchive, "runtime.zip",
        new Uri("https://github.com/example/runtime.zip"), bytes.LongLength, Digest(bytes).ToLowerInvariant());

    private static byte[] InMemoryRuntime()
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var server = new StreamWriter(zip.CreateEntry("llama-server.exe").Open()))
                server.Write("server");
            using var support = new StreamWriter(zip.CreateEntry("lib/support.txt").Open());
            support.Write("support");
        }
        return memory.ToArray();
    }

    private static void AssertFailure(LocalAiDownloadFailure failure, string message, LocalAiDownloadResult result)
        => Assert.Equal(new LocalAiDownloadResult(failure, false, null, message), result);

    private static HttpResponseMessage Ok(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    private static HttpClient Respond(Func<HttpResponseMessage> respond, out Handler handler) => new(handler = new(respond));

    private sealed class Handler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string?> Ranges { get; } = [];
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Ranges.Add(request.Headers.Range?.ToString());
            return Task.FromResult(respond());
        }
    }

    private sealed class ProgressLog : IProgress<LocalAiDownloadProgress>
    {
        public List<LocalAiDownloadProgress> Updates { get; } = [];
        public void Report(LocalAiDownloadProgress value) => Updates.Add(value);
    }

    private sealed class CancellingStream(byte[] content, CancellationTokenSource stop) : MemoryStream(content)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position > 0)
                stop.Cancel();
            return base.ReadAsync(buffer[..1], cancellationToken);
        }
    }
}
