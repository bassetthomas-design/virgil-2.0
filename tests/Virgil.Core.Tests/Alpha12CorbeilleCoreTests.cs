using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class Alpha12CorbeilleCoreTests
{
    [Fact]
    public async Task RecycleUsesReinforcedPlanAndDownloadsKeepCriticalPlan()
    {
        var now = DateTimeOffset.UtcNow;
        var catalog = CleanupZoneCatalog.CreateDefault();
        var policy = new PersonalFolderPolicy(new NoFolders());
        CleanupZonePreview Preview(CleanupZoneId id) => policy.Apply(new(
            Assert.Single(catalog, d => d.Id == id), now, 1, 1, 1024, 0, [], []));
        var recyclePreview = Preview(CleanupZoneId.RecycleBin);
        Assert.True(recyclePreview.Definition.IsPersonalFolder);
        Assert.Equal(RiskLevel.Sensitive, CleanupActionPreviewFactory.Create(recyclePreview).RiskLevel);
        CleanupZonePreview[] selection = [Preview(CleanupZoneId.UserTemporaryFiles), recyclePreview];
        var preview = CleanupSelectionAction.CreatePreview(selection);
        Assert.Equal(RiskLevel.Sensitive, preview.RiskLevel);
        Assert.Equal("Nettoyage — confirmation récapitulative", preview.Title);

        var authority = new ConfirmationService(TimeProvider.System);
        var plan = authority.Issue(preview, new(ConfirmationLevel.Reinforced, null));
        Assert.Equal(ConfirmationLevel.Reinforced, plan.ConfirmationLevel);
        var recycle = new CountingRecycle();
        var execution = new CleanupExecutionService(new NoEffectDisk(recycle), authority, () => now,
            recycle, quarantine: new NoEffectQuarantine());
        var result = await execution.ExecuteSelectionAsync(selection, plan, null, CancellationToken.None);
        Assert.False(result.WasRefused);
        Assert.Equal(1, recycle.EmptyCalls);

        var temporary = Assert.Single(catalog, d => d.Id == CleanupZoneId.UserTemporaryFiles);
        var downloads = CleanupActionPreviewFactory.Create(policy.Apply(new(
            temporary with { Id = CleanupZoneId.OldDownloads }, now, 1, 1, 1024, 0, [], [])));
        Assert.Equal(RiskLevel.Critical, downloads.RiskLevel);
        Assert.Throws<ConfirmationRefusedException>(() => authority.Issue(downloads, new(ConfirmationLevel.Reinforced, null)));
    }

    private sealed class NoFolders : IKnownFoldersProvider
    {
        public IReadOnlyList<KnownFolderPath> GetFolders() => [];
    }
    private sealed class CountingRecycle : IRecycleBinService
    {
        public int QueryCalls { get; private set; }
        public int EmptyCalls { get; private set; }
        public RecycleBinState Query() { QueryCalls++; return new(true, 3, 1024); }
        public RecycleBinActionResult Empty() { EmptyCalls++; return new(true, 3, 1024); }
    }
    private sealed class NoEffectDisk(IRecycleBinService recycle) : ICleanupDisk
    {
        public int Calls { get; private set; }
        public IRecycleBinService RecycleBin { get { Calls++; return recycle; } }
        public CleanupFileState ReadFile(string path) { Calls++; throw new InvalidOperationException(); }
        public void DeleteFile(string path) { Calls++; }
        public IReadOnlyList<string> GetDirectories(string path) { Calls++; return []; }
        public bool HasEntries(string path) { Calls++; return true; }
        public void DeleteEmptyDirectory(string path) { Calls++; }
    }
    private sealed class NoEffectQuarantine : IQuarantineStore
    {
        public int Calls { get; private set; }
        public IReadOnlyList<QuarantineEntry> List() { Calls++; return []; }
        public QuarantineEntry MoveToQuarantine(string path, CleanupZoneDefinition zone, DateTimeOffset now, int retentionDays)
        { Calls++; throw new InvalidOperationException(); }
        public string? ValidateRestore(QuarantineEntry entry) { Calls++; return null; }
        public void Restore(QuarantineEntry entry) { Calls++; }
        public void Purge(QuarantineEntry entry) { Calls++; }
    }
}
