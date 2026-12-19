using System.IO.Compression;
using Virgil.Core.LocalAi;
using Virgil.Infrastructure.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiZipExtractorTests : IDisposable
{
    private readonly string _folder = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), $"virgil-local-ai-{Guid.NewGuid():N}")).FullName;

    private string ArchivePath => Path.Combine(_folder, "runtime.zip");
    private string Target => Path.Combine(_folder, "runtime");

    [Fact]
    public void ExtractsRuntimeAndNestedFiles()
    {
        WriteArchive(zip =>
        {
            WriteEntry(zip, "llama-server.exe", "server");
            zip.CreateEntry("lib/");
            zip.CreateEntry("unused/");
            WriteEntry(zip, @"lib\support.txt", "support");
        });

        Assert.Equal(LocalAiDownloadFailure.None, Extract());
        Assert.Equal("server", File.ReadAllText(Path.Combine(Target, "llama-server.exe")));
        Assert.Equal("support", File.ReadAllText(Path.Combine(Target, "lib", "support.txt")));
        Assert.False(Directory.Exists(Path.Combine(Target, "unused")));
        Assert.Equal(Target, Assert.Single(Directory.GetDirectories(_folder)));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData(@"..\evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("lib/../inside.txt")]
    [InlineData("lib/CON.txt")]
    [InlineData("file.txt:stream")]
    public void RejectsUnsafeNamesBeforeWritingAnything(string entryName)
    {
        WriteArchive(zip =>
        {
            WriteEntry(zip, "llama-server.exe", "server");
            WriteEntry(zip, entryName, "rejected");
        });

        AssertRejectedWithoutWrites(LocalAiDownloadFailure.UnsafeArchive);
    }

    [Theory]
    [InlineData("lib/llama-server.exe")]
    [InlineData("llama-server.exe/")]
    public void RequiresServerFileAtArchiveRoot(string entryName)
    {
        WriteArchive(zip => WriteEntry(zip, entryName, "server"));
        AssertRejectedWithoutWrites(LocalAiDownloadFailure.UnsafeArchive);
    }

    [Fact]
    public void RejectsTooManyEntries()
    {
        WriteArchive(zip =>
        {
            WriteEntry(zip, "llama-server.exe", "server");
            for (var index = 0; index < LocalAiZipExtractor.MaxEntries; index++)
                zip.CreateEntry($"lib/{index}.txt");
        });

        AssertRejectedWithoutWrites(LocalAiDownloadFailure.UnsafeArchive);
    }

    [Fact]
    public void RejectsTotalExpandedSizeAboveLimit()
    {
        WriteArchive(zip =>
        {
            WriteEntry(zip, "llama-server.exe", "server");
            using var entry = zip.CreateEntry("lib/data", CompressionLevel.Fastest).Open();
            var block = new byte[1024 * 1024];
            for (long bytes = 0; bytes < LocalAiZipExtractor.MaxUncompressedBytes; bytes += block.Length)
                entry.Write(block);
        });

        AssertRejectedWithoutWrites(LocalAiDownloadFailure.UnsafeArchive);
    }

    [Fact]
    public void InvalidZipIsRejected()
    {
        File.WriteAllBytes(ArchivePath, [0xA6, 0x13, 0xE2, 0x55]);
        AssertRejectedWithoutWrites(LocalAiDownloadFailure.UnsafeArchive);
    }

    [Fact]
    public void ReplacesOldRuntimeAfterSuccessfulExtraction()
    {
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "obsolete.txt"), "old");
        WriteArchive(zip => WriteEntry(zip, "llama-server.exe", "new"));

        Assert.Equal(LocalAiDownloadFailure.None, Extract());
        Assert.Equal("new", File.ReadAllText(Assert.Single(Directory.GetFiles(Target))));
        Assert.Equal(Target, Assert.Single(Directory.GetDirectories(_folder)));
    }

    [Fact]
    public void CancellationBeforeExtractionLeavesNoFiles()
    {
        WriteArchive(zip => WriteEntry(zip, "llama-server.exe", "server"));
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        AssertRejectedWithoutWrites(LocalAiDownloadFailure.Cancelled, stop.Token);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private LocalAiDownloadFailure Extract(CancellationToken token = default)
        => LocalAiZipExtractor.Extract(ArchivePath, Target, token);

    private void AssertRejectedWithoutWrites(LocalAiDownloadFailure expected, CancellationToken token = default)
    {
        Assert.Equal(expected, Extract(token));
        Assert.False(Directory.Exists(Target));
        Assert.Equal(ArchivePath, Assert.Single(Directory.GetFileSystemEntries(_folder)));
    }

    private void WriteArchive(Action<ZipArchive> writeEntries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            writeEntries(zip);

        File.WriteAllBytes(ArchivePath, memory.ToArray());
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }
}
