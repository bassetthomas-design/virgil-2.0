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
    public async Task CancellationDuringDownloadRemovesPartialFile()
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
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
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

    private LocalAiDownloader Downloader(HttpClient client) => new(client, _folder);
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
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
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
