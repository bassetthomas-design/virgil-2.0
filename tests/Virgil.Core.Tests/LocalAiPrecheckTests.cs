using Virgil.Contracts.LocalAi;
using Virgil.Core.LocalAi;
using Virgil.Infrastructure.LocalAi;
using Xunit;

namespace Virgil.Tests;

public sealed class LocalAiPrecheckTests
{
    private static readonly LocalAiStorageFacts ReadyFacts = new(
        FolderReachable: true,
        FileSystem: "NTFS",
        FreeBytes: LocalAiPins.MinimumFreeBytes,
        TotalRamBytes: LocalAiPins.RecommendedRamBytes);

    [Fact]
    public void SettingsDefaultToDisabledAndOffline()
    {
        var settings = new LocalAiSettings();

        Assert.False(settings.Enabled);
        Assert.Null(settings.ModelFolder);
        Assert.False(settings.AllowNetwork);
        Assert.Equal(1, settings.SchemaVersion);
    }

    [Theory]
    [InlineData("FAT32")]
    [InlineData("fat32")]
    [InlineData("FAT")]
    [InlineData("fat")]
    public void FatIsRejectedEvenWhenFreeSpaceIsUnknown(string fileSystem)
    {
        var facts = ReadyFacts with { FileSystem = fileSystem, FreeBytes = null };
        var result = LocalAiPrecheck.Evaluate(facts);

        Assert.Equal(LocalAiPrecheckStatus.Fat32, result.Status);
        Assert.False(result.CanActivate);
        Assert.Equal(LocalAiPrecheck.Fat32, result.Message);
        Assert.Null(result.RamWarning);
    }

    [Theory]
    [InlineData("NTFS")]
    [InlineData("exFAT")]
    public void SupportedFileSystemsAreReadyAtExactlySixGiB(string fileSystem)
    {
        var facts = ReadyFacts with { FileSystem = fileSystem, FreeBytes = 6L * 1024 * 1024 * 1024 };
        var result = LocalAiPrecheck.Evaluate(facts);

        Assert.Equal(LocalAiPrecheckStatus.Ready, result.Status);
        Assert.True(result.CanActivate);
        Assert.Equal(LocalAiPrecheck.Ready, result.Message);
        Assert.Null(result.RamWarning);
    }

    [Theory]
    [InlineData(6L * 1024 * 1024 * 1024 - 1)]
    [InlineData(null)]
    public void InsufficientOrUnknownFreeSpaceIsRejected(long? freeBytes)
    {
        var result = LocalAiPrecheck.Evaluate(ReadyFacts with { FreeBytes = freeBytes });

        Assert.Equal(LocalAiPrecheckStatus.NotEnoughSpace, result.Status);
        Assert.False(result.CanActivate);
        Assert.Equal(LocalAiPrecheck.NotEnoughSpace, result.Message);
    }

    [Fact]
    public void MissingFolderTakesPrecedenceOverFileSystemAndSpace()
    {
        var facts = new LocalAiStorageFacts(false, "FAT32", 0, null);
        var result = LocalAiPrecheck.Evaluate(facts);

        Assert.Equal(LocalAiPrecheckStatus.FolderUnavailable, result.Status);
        Assert.False(result.CanActivate);
        Assert.Equal(LocalAiPrecheck.FolderUnavailable, result.Message);
        Assert.Equal(LocalAiPrecheck.RamUnknown, result.RamWarning);
    }

    [Fact]
    public void EightGiBOfRamWarnsAndAllowsActivation()
    {
        var facts = ReadyFacts with { TotalRamBytes = 8UL * 1024 * 1024 * 1024 };
        var result = LocalAiPrecheck.Evaluate(facts);

        Assert.True(result.CanActivate);
        Assert.Equal(LocalAiPrecheck.LowRam, result.RamWarning);
    }

    [Fact]
    public void SixteenGiBOfRamAllowsActivationWithoutWarning()
    {
        var facts = ReadyFacts with { TotalRamBytes = 16UL * 1024 * 1024 * 1024 };

        var result = LocalAiPrecheck.Evaluate(facts);

        Assert.True(result.CanActivate);
        Assert.Null(result.RamWarning);
    }

    [Fact]
    public void UnknownRamWarnsAndAllowsActivation()
    {
        var result = LocalAiPrecheck.Evaluate(ReadyFacts with { TotalRamBytes = null });

        Assert.True(result.CanActivate);
        Assert.Equal(LocalAiPrecheck.RamUnknown, result.RamWarning);
    }

    [Fact]
    public void Fat32AndLowRamAreBothReported()
    {
        var facts = ReadyFacts with { FileSystem = "FAT32", TotalRamBytes = 8UL * 1024 * 1024 * 1024 };

        var result = LocalAiPrecheck.Evaluate(facts);

        Assert.Equal(LocalAiPrecheckStatus.Fat32, result.Status);
        Assert.False(result.CanActivate);
        Assert.Equal(LocalAiPrecheck.Fat32, result.Message);
        Assert.Equal(LocalAiPrecheck.LowRam, result.RamWarning);
    }

    [Fact]
    public void PinsContainLowercaseSha256ValuesAndAModelLargerThanFourGiB()
    {
        const string lowercaseSha256 = @"\A[0-9a-f]{64}\z";

        Assert.Matches(lowercaseSha256, LocalAiPins.LlamaArchiveSha256);
        Assert.Matches(lowercaseSha256, LocalAiPins.ModelSha256);
        Assert.True(LocalAiPins.ModelBytes > 4L * 1024 * 1024 * 1024);
    }

    [Fact]
    [Trait("Category", "Windows")]
    public void ProbeReturnsUnavailableForAMissingFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var facts = new WindowsLocalAiStorageProbe().Read(folder);

        Assert.False(facts.FolderReachable);
    }
}
