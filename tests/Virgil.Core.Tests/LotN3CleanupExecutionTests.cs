using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotN3CleanupExecutionTests
{
    [Fact]
    public async Task Each_eligible_candidate_has_an_outcome_without_changing_legacy_counts()
    {
        using var sandbox = new Sandbox();
        var deleted = sandbox.FileAt("allowed/a.tmp");
        var locked = sandbox.FileAt("allowed/b.tmp");
        var readOnly = sandbox.FileAt("allowed/c.tmp");
        var protectedName = sandbox.FileAt("allowed/network/d.tmp");
        var personal = sandbox.FileAt("personal/e.tmp");
        var absent = Path.Combine(sandbox.Root, "allowed", "f.tmp");
        var allowed = Path.Combine(sandbox.Root, "allowed");
        var other = Path.Combine(sandbox.Root, "personal");
        var definition = sandbox.Zone;
        sandbox.Zone = definition with
        {
            ValidatedRemnantRoot = null,
            RemnantAllowedRoot = null,
            RemnantZones =
            [
                definition with { RootPath = allowed, ValidatedRemnantRoot = allowed },
                definition with { RootPath = other, ValidatedRemnantRoot = other }
            ]
        };
        sandbox.Disk.Failures[locked] = new IOException();
        sandbox.Disk.Failures[readOnly] = new UnauthorizedAccessException();
        var result = await sandbox.Execute(
            new PersonalFolderPolicy(new KnownFolders([new(KnownFolder.Documents, personal)])),
            deleted, locked, readOnly, protectedName, personal, absent);

        Assert.Equal(1, result.DeletedFiles);
        Assert.Equal(3, result.SkippedFiles);
        Assert.Equal(2, result.ErrorFiles);
        Assert.Equal(CleanupStepStatus.PartialFailure, result.Status);
        Assert.Equal(new[]
        {
            "Suppression impossible (fichier verrouillé, en lecture seule ou droits insuffisants) : " + Path.Combine("allowed", "b.tmp") + ".",
            "Suppression impossible (fichier verrouillé, en lecture seule ou droits insuffisants) : " + Path.Combine("allowed", "c.tmp") + "."
        }, result.Errors);
        var items = Items(result).Where(item => new[] { deleted, locked, readOnly, protectedName, personal, absent }.Contains(item.Path)).ToArray();
        Assert.Collection(items,
            item => Assert.Equal((deleted, "Deleted", null, null), item),
            item => AssertFailure(item, locked, "IOException"),
            item =>
            {
                AssertFailure(item, readOnly, "UnauthorizedAccessException");
                Assert.Contains("droits administrateur ou fichier en lecture seule", item.Reason);
                Assert.Contains("0x80070005", item.Code);
            },
            item => AssertSkip(item, protectedName),
            item => AssertSkip(item, personal),
            item => AssertSkip(item, absent));
    }

    [Fact]
    public async Task Empty_directories_are_removed_deepest_first_and_only_for_remnants()
    {
        using var sandbox = new Sandbox();
        var file = sandbox.FileAt("cache/old/a.tmp");
        var result = await sandbox.Execute(new PersonalFolderPolicy(new KnownFolders([])), file);
        var child = Path.GetDirectoryName(file)!;
        Assert.Equal(new[] { child, Path.GetDirectoryName(child)!, sandbox.Root }, sandbox.Disk.DeletedDirectories);
        Assert.Equal(4, Items(result).Count);
        Assert.False(Directory.Exists(sandbox.Root));

        using var ordinary = new Sandbox();
        ordinary.Zone = ordinary.Zone with { Id = CleanupZoneId.UserTemporaryFiles };
        await ordinary.Execute(new PersonalFolderPolicy(new KnownFolders([])), ordinary.FileAt("cache/a.tmp"));
        Assert.Empty(ordinary.Disk.DeletedDirectories);
        Assert.True(Directory.Exists(ordinary.Root));
    }

    [Fact]
    public async Task Nonempty_and_known_directories_are_kept_and_directory_failures_have_their_own_outcome()
    {
        using var sandbox = new Sandbox();
        var file = sandbox.FileAt("cache/deep/a.tmp");
        var child = Path.GetDirectoryName(file)!;
        var retained = sandbox.FileAt("network/b.tmp");
        sandbox.Disk.DirectoryFailure = child;
        var result = await sandbox.Execute(new PersonalFolderPolicy(new KnownFolders([])), file, retained);
        Assert.Equal(0, result.ErrorFiles);
        AssertFailure(Assert.Single(Items(result), item => item.Path == child), child, "IOException");
        Assert.Empty(sandbox.Disk.DeletedDirectories);
        Assert.True(File.Exists(retained));

        using var known = new Sandbox();
        await known.Execute(new PersonalFolderPolicy(new KnownFolders([new(KnownFolder.Documents, known.Root)])),
            known.FileAt("a.tmp"));
        Assert.Empty(known.Disk.DeletedDirectories);
        Assert.True(Directory.Exists(known.Root));
    }

    [Fact, Trait("Category", "Windows")]
    public async Task Reparse_points_are_never_removed()
    {
        using var sandbox = new Sandbox();
        var target = Directory.CreateDirectory(Path.Combine(sandbox.Root, "target"));
        var link = Path.Combine(sandbox.Root, "link");
        Directory.CreateSymbolicLink(link, target.FullName);
        var file = sandbox.FileAt("link/a.tmp");
        var result = await sandbox.Execute(new PersonalFolderPolicy(new KnownFolders([])), file);
        Assert.Equal(0, result.DeletedFiles);
        Assert.Equal(1, result.SkippedFiles);
        Assert.Empty(sandbox.Disk.DeletedDirectories);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Default_decisions_and_protected_software_stay_strict()
    {
        CleanupZoneId[] defaults =
        [
            CleanupZoneId.UserTemporaryFiles, CleanupZoneId.UserCrashDumps, CleanupZoneId.DirectXShaderCache,
            CleanupZoneId.WindowsTemporaryFiles, CleanupZoneId.WindowsThumbnailCache, CleanupZoneId.WindowsErrorReports,
            CleanupZoneId.TechnicalLogs, CleanupZoneId.BattleNetCache, CleanupZoneId.VisualStudioCache, CleanupZoneId.InternetCache
        ];
        Assert.Equal(Enum.GetValues<CleanupZoneId>().Length, CleanupSelectionPolicy.DefaultDecisions.Count);
        foreach (var id in Enum.GetValues<CleanupZoneId>())
        {
            var zone = new CleanupZoneDefinition(id, "Test", "", "", TimeSpan.Zero, CleanupRiskLevel.Low, "", "", "", 0);
            var preview = new CleanupZonePreview(zone, DateTimeOffset.UtcNow, 1, 1, 1, 0, [], []);
            Assert.Equal(defaults.Contains(id), CleanupSelectionPolicy.DefaultDecisions[id]);
            Assert.Equal(defaults.Contains(id), CleanupSelectionPolicy.IsSelectedByDefault(preview));
        }
        foreach (var name in new[]
        {
            "microsoft", "windows", "nvidia", "amd", "intel", "realtek", "virgil", "antivirus", "security",
            "defender", "avast", "avg", "kaspersky", "bitdefender", "eset", "mcafee", "norton", "sophos",
            "malwarebytes", "crowdstrike", "sentinel", "trendmicro", "avira", "fsecure", "netframework",
            "dotnet", "visualc", "vcredist", "runtime", "driver", "commonfiles", "packages", "packagecache", "net", "vc"
        })
            Assert.True(LeftoverAnalyzer.IsProtected(name), name);
    }

    private static void AssertFailure((string Path, string Result, string? Reason, string? Code) item, string path, string code)
    {
        Assert.Equal(path, item.Path);
        Assert.Equal("Failed", item.Result);
        Assert.StartsWith(code, item.Code);
    }

    private static void AssertSkip((string Path, string Result, string? Reason, string? Code) item, string path)
    {
        Assert.Equal(path, item.Path);
        Assert.Equal("Skipped", item.Result);
        Assert.False(string.IsNullOrWhiteSpace(item.Reason));
    }

    private static IReadOnlyList<(string Path, string Result, string? Reason, string? Code)> Items(CleanupStepResult result)
    {
        var property = typeof(CleanupStepResult).GetProperty("Items");
        Assert.NotNull(property);
        var items = Assert.IsAssignableFrom<System.Collections.IEnumerable>(property.GetValue(result));
        return items.Cast<object>().Select(item =>
        {
            object? Read(string name) => item.GetType().GetProperty(name)?.GetValue(item);
            return ((string)Read("Path")!, Read("Result")!.ToString()!, (string?)Read("Reason"), (string?)Read("Code"));
        }).ToArray();
    }

    private sealed class Sandbox : IDisposable
    {
        private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("virgil-n3-");
        public string Root { get; }
        public RecordingDisk Disk { get; } = new();
        public CleanupZoneDefinition Zone { get; set; }
        public Sandbox()
        {
            Root = Directory.CreateDirectory(Path.Combine(_sandbox.FullName, "old-applet")).FullName;
            Zone = new(CleanupZoneId.SoftwareLeftovers, "Ancien outil", "", Root, TimeSpan.Zero,
                CleanupRiskLevel.Medium, "", "", "", 0)
            {
                ValidatedRemnantRoot = Root,
                RemnantAllowedRoot = _sandbox.FullName,
                Classification = CleanupClassification.AdvancedCleanable
            };
        }

        public string FileAt(string relativePath)
        {
            var path = Path.GetFullPath(Path.Combine(Root, relativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "test");
            return path;
        }

        public Task<CleanupStepResult> Execute(PersonalFolderPolicy personal, params string[] paths)
        {
            var now = DateTimeOffset.UtcNow;
            var candidates = paths.Select(path => new CleanupCandidate(Zone.Id, path, Path.GetRelativePath(Root, path),
                4, now.AddDays(-7), true, null)).ToArray();
            var preview = new CleanupZonePreview(Zone, now, paths.Length, paths.Length, 4L * paths.Length, 0, candidates, []);
            preview = preview with { Definition = personal.Apply(preview).Definition };
            var authority = new ConfirmationService(TimeProvider.System);
            var action = CleanupActionPreviewFactory.Create(preview);
            var plan = authority.Issue(action, new(RiskConfirmationPolicy.RequiredLevel(action.RiskLevel),
                action.RiskLevel == RiskLevel.Critical ? ConfirmationService.ExpectedCriticalText(action) : null));
            return new CleanupExecutionService(Disk, authority, personal: personal)
                .ExecuteZoneAsync(preview, plan, null, CancellationToken.None);
        }

        public void Dispose() => _sandbox.Delete(true);
    }

    private sealed class KnownFolders(IReadOnlyList<KnownFolderPath> values) : IKnownFoldersProvider
    {
        public IReadOnlyList<KnownFolderPath> GetFolders() => values;
    }

    private sealed class RecordingDisk : ICleanupDisk
    {
        public Dictionary<string, Exception> Failures { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> DeletedDirectories { get; } = [];
        public string? DirectoryFailure { get; set; }
        public IRecycleBinService RecycleBin => null!;
        public CleanupFileState ReadFile(string path) => new(new FileInfo(path).Length, DateTimeOffset.UtcNow.AddDays(-30));
        public void DeleteFile(string path)
        {
            if (Failures.TryGetValue(path, out var failure)) throw failure;
            File.Delete(path);
        }
        public IReadOnlyList<string> GetDirectories(string path) => Directory.GetDirectories(path);
        public bool HasEntries(string path) => Directory.EnumerateFileSystemEntries(path).Any();
        public void DeleteEmptyDirectory(string path)
        {
            if (path == DirectoryFailure) throw new IOException("Dossier verrouillé.");
            Directory.Delete(path, false);
            DeletedDirectories.Add(path);
        }
    }
}
