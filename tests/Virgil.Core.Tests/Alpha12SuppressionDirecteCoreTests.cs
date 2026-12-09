using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Virgil.Core.Reports;
using Virgil.Infrastructure.Windows;
using Xunit;

namespace Virgil.Tests;

public sealed class Alpha12SuppressionDirecteCoreTests
{
    private static readonly CancellationToken Token = CancellationToken.None;

    public static IEnumerable<object[]> Zones() => CleanupZoneCatalog.CreateDefault()
        .Where(zone => zone.IsExecutable && zone.Id != CleanupZoneId.RecycleBin && !SystemCleanupZones.Handles(zone.Id) &&
            zone.Classification is CleanupClassification.Cleanable or CleanupClassification.AdvancedCleanable)
        .Select(zone => zone.Id).Concat([CleanupZoneId.OldDownloads, CleanupZoneId.SoftwareLeftovers])
        .Select(id => new object[] { id });

    [Theory, MemberData(nameof(Zones)), Trait("Category", "Windows")]
    public async Task Deletes_only_eligible_unlocked_files(CleanupZoneId id)
    {
        var sandbox = Directory.CreateTempSubdirectory("virgil-c14-");
        var root = Directory.CreateDirectory(Path.Combine(sandbox.FullName, "zone")).FullName;
        var now = DateTimeOffset.UtcNow;
        var personal = new PersonalFolderPolicy(new Sources());
        var prefix = id == CleanupZoneId.WindowsThumbnailCache ? "thumbcache_" : "";
        var extension = id switch
        {
            CleanupZoneId.WindowsThumbnailCache => ".db",
            CleanupZoneId.TechnicalLogs => ".log",
            _ => ".tmp"
        };
        var folder = id == CleanupZoneId.BrowserFirefoxCache
            ? Directory.CreateDirectory(Path.Combine(root, "cache2")).FullName : root;
        var eligible = Path.Combine(folder, prefix + "a" + extension);
        var protectedPath = Path.Combine(folder, "photo.jpg");
        var locked = Path.Combine(folder, prefix + "b" + extension);
        var readOnly = Path.Combine(folder, prefix + "c" + extension);
        byte[] payload = [10, 20, 30, 40];
        try
        {
            foreach (var path in new[] { eligible, protectedPath, locked, readOnly })
            {
                await File.WriteAllBytesAsync(path, payload, Token);
                File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddDays(-100));
            }
            var preview = await Scan();
            var candidates = preview.Candidates.Select(candidate => candidate.FullPath == protectedPath
                ? candidate with { IsEligible = true, ExclusionReason = null } : candidate).ToArray();
            preview = preview with
            {
                Candidates = candidates,
                EligibleFileCount = candidates.Count(candidate => candidate.IsEligible),
                EligibleBytes = candidates.Where(candidate => candidate.IsEligible).Sum(candidate => candidate.SizeBytes)
            };
            Assert.Contains(candidates, candidate => candidate.FullPath == protectedPath);
            File.SetAttributes(readOnly, File.GetAttributes(readOnly) | FileAttributes.ReadOnly);
            var quarantineBefore = QuarantineSnapshot();
            CleanupStepResult result;
            using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var authority = new ConfirmationService(TimeProvider.System);
                result = await new CleanupExecutionService(new CleanupDisk(), authority, personal: personal)
                    .ExecuteZoneAsync(preview, Issue(authority, CleanupActionPreviewFactory.Create(preview)), null, Token);
            }
            Assert.False(File.Exists(eligible));
            foreach (var path in new[] { protectedPath, locked, readOnly })
                Assert.Equal(payload, await File.ReadAllBytesAsync(path, Token));
            Assert.Equal(1, result.DeletedFiles);
            Assert.Equal(payload.Length, result.DeletedBytes);
            Assert.Equal(0, result.QuarantinedFiles);
            Assert.Equal(1, result.SkippedFiles);
            Assert.Equal(2, result.ErrorFiles);
            Assert.Equal(CleanupStepStatus.PartialFailure, result.Status);
            Assert.Equal(new[] { Failure(preview, locked), Failure(preview, readOnly) }.Order(), result.Errors.Order());
            Assert.False(Directory.Exists(Path.Combine(sandbox.FullName, "quarantine")));
            Assert.Empty(Directory.EnumerateDirectories(sandbox.FullName, ".quarantine", SearchOption.AllDirectories));
            Assert.Equal(quarantineBefore, QuarantineSnapshot());
            File.SetAttributes(readOnly, File.GetAttributes(readOnly) & ~FileAttributes.ReadOnly);
            var rescanned = await Scan();
            Assert.Contains(rescanned.Candidates, candidate => candidate.FullPath == locked);
            Assert.Contains(rescanned.Candidates, candidate => candidate.FullPath == readOnly);
            Assert.DoesNotContain(rescanned.Candidates, candidate => candidate.FullPath == eligible);
        }
        finally
        {
            if (File.Exists(readOnly))
                File.SetAttributes(readOnly, File.GetAttributes(readOnly) & ~FileAttributes.ReadOnly);
            sandbox.Delete(true);
        }

        async Task<CleanupZonePreview> Scan()
        {
            if (id == CleanupZoneId.OldDownloads)
            {
                var sources = new Sources([new(KnownFolder.Downloads, root)]);
                var scanner = new AdditionalCleanupScanner(sources, sources, sources,
                    new LeftoverAnalyzer(), new PersonalFolderPolicy(sources), TimeProvider.System);
                return Assert.Single(await scanner.ScanAsync(Token));
            }
            if (id == CleanupZoneId.SoftwareLeftovers)
            {
                var footprint = new SoftwareFootprintCandidate("Dofus", root, sandbox.FullName,
                    Sources.Read(root), [], now);
                return personal.Apply(Assert.Single(new LeftoverAnalyzer().Analyze(new([], [], [footprint]), now)));
            }
            var zone = Zone(id) with { RootPath = root };
            return personal.Apply(Assert.Single(await new CleanupPreviewService([zone]).PreviewAsync(null, Token)));
        }
    }

    [Fact, Trait("Category", "Windows")]
    public async Task Reads_before_delete_and_never_calls_disk_for_protected_candidates()
    {
        var sandbox = Directory.CreateTempSubdirectory("virgil-c14-ports-");
        try
        {
            var zone = Zone(CleanupZoneId.UserTemporaryFiles) with { RootPath = sandbox.FullName };
            var now = DateTimeOffset.UtcNow;
            var candidates = new List<CleanupCandidate>();
            foreach (var name in new[] { "a.tmp", "b.tmp", "photo.jpg" })
            {
                var path = Path.Combine(sandbox.FullName, name);
                await File.WriteAllTextAsync(path, "fixture", Token);
                candidates.Add(new(zone.Id, path, name, 7, now.AddDays(-3), true, null));
            }
            var preview = new CleanupZonePreview(zone, now, 3, 3, 21, 0, candidates, []);
            var disk = new RecordingDisk();
            var progress = new RecordingProgress();
            var authority = new ConfirmationService(TimeProvider.System);
            var result = await new CleanupExecutionService(disk, authority)
                .ExecuteZoneAsync(preview, Issue(authority, CleanupActionPreviewFactory.Create(preview)), progress, Token);
            Assert.Equal(new[] { "Read:a.tmp", "Delete:a.tmp", "Read:b.tmp", "Delete:b.tmp" }, disk.Calls);
            Assert.Equal(1, result.DeletedFiles);
            Assert.Equal(37, result.DeletedBytes);
            Assert.Equal(1, result.ErrorFiles);
            Assert.Equal(Failure(preview, candidates[1].FullPath), Assert.Single(result.Errors));
            Assert.Equal(new[] { "Suppression", "Terminé" }, progress.Steps.Distinct());
        }
        finally { sandbox.Delete(true); }
    }

    [Fact]
    public void Execution_has_no_quarantine_dependency()
    {
        Assert.DoesNotContain(typeof(CleanupExecutionService).GetConstructors().SelectMany(ctor => ctor.GetParameters()),
            parameter => parameter.ParameterType == typeof(IQuarantineStore));
        var source = File.ReadAllText(Path.Combine(TestRepositoryRoot.FindRepositoryRoot(),
            "src", "Virgil.Core", "Cleanup", "CleanupExecutionService.cs"));
        Assert.Contains("_disk.DeleteFile(fullPath)", source);
        Assert.DoesNotContain("MoveToQuarantine", source);
        Assert.DoesNotContain("IQuarantineStore", source);
    }

    [Fact]
    public async Task Previews_are_irreversible_and_keep_risk_and_critical_confirmation()
    {
        var temp = Preview(Zone(CleanupZoneId.UserTemporaryFiles));
        var recycle = Preview(Zone(CleanupZoneId.RecycleBin));
        var action = CleanupActionPreviewFactory.Create(temp);
        Assert.Equal(Reversibility.None, action.Reversibility);
        Assert.Equal("Suppression définitive des seuls fichiers techniques éligibles.", Assert.Single(action.Effects));
        Assert.Equal(RiskLevel.Low, action.RiskLevel);
        var selection = CleanupSelectionAction.CreatePreview([temp, recycle]);
        Assert.Equal(Reversibility.None, selection.Reversibility);
        Assert.Equal(RiskLevel.Sensitive, selection.RiskLevel);
        Assert.Equal("Nettoyage — confirmation récapitulative", selection.Title);
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var sources = new Sources([new(KnownFolder.Downloads, root)]);
        var scanner = new AdditionalCleanupScanner(sources, sources, sources, new LeftoverAnalyzer(),
            new PersonalFolderPolicy(sources), TimeProvider.System);
        var download = CleanupActionPreviewFactory.Create(Assert.Single(await scanner.ScanAsync(Token)));
        Assert.Equal(RiskLevel.Critical, download.RiskLevel);
        Assert.Equal("Suppression définitive après confirmation, sans restauration possible.", Assert.Single(download.Effects));
        var authority = new ConfirmationService(TimeProvider.System);
        Assert.Throws<ConfirmationRefusedException>(() => authority.Issue(download, new(ConfirmationLevel.Reinforced, null)));
        var remnant = Path.Combine(root, "dofus");
        var old = DateTimeOffset.UtcNow.AddDays(-100);
        var footprint = new SoftwareFootprintCandidate("Dofus", remnant, root, [new(Path.Combine(remnant, "a.tmp"), 7, old)], [], old);
        var policy = new PersonalFolderPolicy(new Sources([new(KnownFolder.Documents, root)]));
        var leftover = CleanupActionPreviewFactory.Create(policy.Apply(Assert.Single(new LeftoverAnalyzer().Analyze(new([], [], [footprint]), old))));
        Assert.Equal(RiskLevel.Critical, leftover.RiskLevel);
        Assert.Equal("Suppression définitive des fichiers uniquement.", Assert.Single(leftover.Effects));
    }

    [Fact]
    public void Result_effects_describe_files_and_recycle_bin_separately()
    {
        var selection = new CleanupSelectionActionResult(new([
            Step(CleanupZoneId.UserTemporaryFiles, 2, 2048), Step(CleanupZoneId.RecycleBin, 3, 1024)], null));
        Assert.Equal(new[]
        {
            "2 fichiers supprimés définitivement (2 Ko libérés).",
            "Corbeille : 3 fichiers supprimés, 1024 octets libérés. Suppression irréversible."
        }, selection.Effects);
        var result = new CleanupMaintenanceResult("test", Step(CleanupZoneId.UserTemporaryFiles, 1, 1024));
        Assert.Equal("1 fichier supprimé définitivement (1 Ko libérés).", Assert.Single(result.Effects));
    }

    [Fact]
    public void Report_attributes_only_recycle_bytes_to_recycle_bin()
    {
        var now = DateTimeOffset.UtcNow;
        var mapped = ReportMapper.FromCleanup(new(now, now, TimeSpan.Zero,
            [Step(CleanupZoneId.UserTemporaryFiles, 3, 1024), Step(CleanupZoneId.RecycleBin, 2, 2048)], []), 2);
        Assert.Equal("3 fichiers supprimés définitivement (1 Ko libérés).", mapped.ExecutedActions[0].Result);
        Assert.Equal("2 fichier(s), 2 Ko libérés, 0 ignorés.", mapped.ExecutedActions[1].Result);
        Assert.Equal("3 fichiers supprimés définitivement (1 Ko libérés). Corbeille : 2 Ko libérés.", mapped.Summary);
        Assert.Contains("Suppression définitive : 1 Ko\n3 fichiers supprimés définitivement (1 Ko libérés)\nCorbeille — espace libéré : 2 Ko", mapped.SimpleView);
        foreach (var text in mapped.ExecutedActions.Select(action => action.Result).Append(mapped.Summary).Append(mapped.SimpleView))
            Assert.DoesNotContain("quarantaine", text, StringComparison.OrdinalIgnoreCase);
    }

    private static CleanupZoneDefinition Zone(CleanupZoneId id) =>
        CleanupZoneCatalog.CreateDefault().Single(zone => zone.Id == id);

    private static CleanupZonePreview Preview(CleanupZoneDefinition zone) =>
        new(zone, DateTimeOffset.UtcNow, 1, 1, 7, 0,
            [new(zone.Id, Path.Combine(zone.RootPath, "old.tmp"), "old.tmp", 7, DateTimeOffset.UtcNow.AddDays(-3), true, null)], []);

    private static CleanupStepResult Step(CleanupZoneId id, int count, long bytes) =>
        new(Zone(id), CleanupStepStatus.Completed, count, bytes, 0, 0, TimeSpan.Zero, []);

    private static ConfirmedPlan Issue(ConfirmationService authority, ActionPreview preview) =>
        authority.Issue(preview, new(RiskConfirmationPolicy.RequiredLevel(preview.RiskLevel),
            preview.RiskLevel == RiskLevel.Critical ? ConfirmationService.ExpectedCriticalText(preview) : null));

    private static string Failure(CleanupZonePreview preview, string path) =>
        "Suppression impossible (fichier verrouillé, en lecture seule ou droits insuffisants) : " +
        preview.Candidates.Single(candidate => candidate.FullPath == path).LogicalPath + ".";

    private static string[] QuarantineSnapshot()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Virgil", "Quarantine");
        return Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(path => $"{Path.GetRelativePath(root, path)}:{new FileInfo(path).Length}")
                .Order(StringComparer.Ordinal).Prepend("présent").ToArray()
            : ["absent"];
    }

    private sealed class Sources(IReadOnlyList<KnownFolderPath>? folders = null)
        : IKnownFoldersProvider, IDownloadsSource, ISoftwareFootprintSource
    {
        public IReadOnlyList<KnownFolderPath> GetFolders() => folders ?? [];
        public IReadOnlyList<FootprintFile> ReadFiles(string root, CancellationToken token) => Directory.Exists(root)
            ? Read(root) : [new(Path.Combine(root, "a.tmp"), 7, DateTimeOffset.UtcNow.AddDays(-100))];
        public Task<SoftwareFootprintSnapshot> ReadAsync(CancellationToken token) => Task.FromResult(new SoftwareFootprintSnapshot([], [], []));
        public static FootprintFile[] Read(string root) => Directory.EnumerateFiles(root)
            .Select(path => new FootprintFile(path, new FileInfo(path).Length, File.GetLastWriteTimeUtc(path))).ToArray();
    }

    private sealed class RecordingDisk : ICleanupDisk, IRecycleBinService
    {
        public List<string> Calls { get; } = [];
        public IRecycleBinService RecycleBin => this;
        public RecycleBinState Query() => throw new InvalidOperationException();
        public RecycleBinActionResult Empty() => throw new InvalidOperationException();
        public CleanupFileState ReadFile(string path)
        {
            Calls.Add("Read:" + Path.GetFileName(path));
            return new(37, DateTimeOffset.UtcNow.AddDays(-3));
        }
        public void DeleteFile(string path)
        {
            Calls.Add("Delete:" + Path.GetFileName(path));
            if (Path.GetFileName(path) == "b.tmp") throw new IOException();
        }
        public IReadOnlyList<string> GetDirectories(string path) => throw new InvalidOperationException();
        public bool HasEntries(string path) => throw new InvalidOperationException();
        public void DeleteEmptyDirectory(string path) => throw new InvalidOperationException();
    }

    private sealed class RecordingProgress : IProgress<CleanupProgress>
    {
        public List<string> Steps { get; } = [];
        public void Report(CleanupProgress value) => Steps.Add(value.Step);
    }
}
