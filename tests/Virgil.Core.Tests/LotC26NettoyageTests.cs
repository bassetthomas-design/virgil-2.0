using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Virgil.Contracts;
using Virgil.Contracts.Actions;
using Virgil.Core.Actions;
using Virgil.Core.Cleanup;
using Xunit;

namespace Virgil.Tests;

public sealed class LotC26NettoyageTests
{
    [Fact]
    public void T1_PreservesUnpairedSurrogate()
    {
        var preview = new ActionPreview("test.c26", "Titre é \ud800", RiskLevel.Low, ["a", "b:c"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = "v", ["Size:0"] = "1" },
            ["Effet"], false, false, Reversibility.None, []);
        Assert.Equal("808286126B9E950084EB8A18AB5F94B0EF1DA54C4EC15D5C91F59CBD464A2162", ActionPreviewHasher.Hash(preview));
    }

    [Fact]
    public void T2_PreservesLargePreviewHash() =>
        Assert.Equal("686CBF89C8F65092E3D4A3D73A6199BFCA75601FD3FF6025CD5B55EFA44BDE2C",
            ActionPreviewHasher.Hash(BravePlan(30_000)));

    [Fact]
    public void T3_HashesOneHundredThousandTargetsUnderTenSeconds()
    {
        var preview = BravePlan(100_000);
        var timer = Stopwatch.StartNew();
        ActionPreviewHasher.Hash(preview);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), $"Hash : {timer.Elapsed}");
    }

    [Fact]
    public void T4_RiskMatchesCompletePreview()
    {
        var (normal, reinforced, personal) = RiskZones();
        var windowsOld = Zone(CleanupZoneId.WindowsOld);
        var recycleBin = Zone(CleanupZoneId.RecycleBin);
        var riskOf = typeof(CleanupSelectionAction).GetMethod("RiskOf")?
            .CreateDelegate<Func<IReadOnlyList<CleanupZonePreview>, RiskLevel>>();
        Assert.NotNull(riskOf);
        IReadOnlyList<CleanupZonePreview>[] selections = [[normal], [reinforced], [personal], [windowsOld], [recycleBin], [normal, personal], []];
        foreach (var selection in selections)
            Assert.Equal(CleanupSelectionAction.CreatePreview(selection).RiskLevel, riskOf(selection));
        Assert.True(riskOf([reinforced]) >= RiskLevel.Sensitive);
        Assert.Equal(RiskLevel.Critical, riskOf([personal]));
        Assert.Equal(RiskLevel.Critical, riskOf([windowsOld]));
        Assert.Equal(RiskLevel.Critical, riskOf([normal, personal]));
        Assert.Equal(RiskLevel.Low, riskOf([]));
    }

    [Fact]
    public void T5_SensitiveCountMatchesOriginalFormula()
    {
        var (normal, reinforced, personal) = RiskZones();
        CleanupZonePreview[] selection = [normal, reinforced, personal];
        var expected = selection.Where(p => CleanupActionPreviewFactory.Create(p).RiskLevel >= RiskLevel.Sensitive)
            .Sum(p => p.EligibleFileCount).ToString(CultureInfo.InvariantCulture);
        Assert.Equal(expected, CleanupSelectionAction.CreatePreview(selection).Parameters["Sensitive"]);
    }

    [Fact]
    public void T6_DeliversLatestValueAndSupportsSynchronousReports()
    {
        var context = new QueueContext();
        var delivered = new List<string>();
        var progress = CreateProgress(delivered.Add, context);
        for (var i = 1; i <= 10_000; i++) progress.Report($"v{i}");
        Assert.Equal(1, context.PostCount);
        Assert.Empty(delivered);
        context.Drain();
        Assert.Equal(["v10000"], delivered);

        progress.Report("w1");
        progress.Report("w2");
        Assert.Equal(2, context.PostCount);
        context.Drain();
        Assert.Equal(["v10000", "w2"], delivered);

        OnContext(context, () => progress.Report("x"));
        Assert.Equal(2, context.PostCount);
        Assert.Equal(["v10000", "w2", "x"], delivered);
        CreateProgress(delivered.Add, null).Report("y");
        Assert.Equal(["v10000", "w2", "x", "y"], delivered);
        Assert.Throws<ArgumentNullException>(() => progress.Report(null!));
    }

    [Fact]
    public async Task T6_UiReportDoesNotReleaseQueuedFlush()
    {
        var context = new QueueContext();
        var delivered = new List<string>();
        var progress = CreateProgress(delivered.Add, context);

        await Task.Run(() => progress.Report("premier"));
        OnContext(context, () => progress.Report("interface"));
        await Task.Run(() => progress.Report("dernier"));

        Assert.Equal(1, context.PostCount);
        Assert.Equal(["interface"], delivered);
        OnContext(context, context.Drain);
        Assert.Equal(["interface", "dernier"], delivered);
    }

    [Fact]
    public async Task T7_ReportsEveryThousandFiles()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var now = DateTimeOffset.UtcNow;
            for (var i = 0; i < 2500; i++)
            {
                var path = Path.Combine(root.FullName, $"f{i}.tmp");
                File.WriteAllText(path, "temp");
                File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddDays(-3));
            }
            var zone = new CleanupZoneDefinition(CleanupZoneId.UserTemporaryFiles, "Zone test", "Description",
                root.FullName, TimeSpan.Zero, CleanupRiskLevel.Low, "Attention", "Effet", "Non touché", 1);
            var progress = new ProgressRecorder();
            var previews = await new CleanupPreviewService([zone], () => now).PreviewAsync(progress, CancellationToken.None);
            Assert.Equal(2500, Assert.Single(previews).Candidates.Count);
            var reports = progress.Values.ToArray();
            Assert.Equal("Analyse de Zone test.", reports[0].Message);
            Assert.Equal("Prévisualisation terminée.", reports[^1].Message);
            var counts = reports.Where(p => p.Message.EndsWith("fichiers lus.", StringComparison.Ordinal)).ToArray();
            Assert.Equal(["Analyse de Zone test : 1000 fichiers lus.", "Analyse de Zone test : 2000 fichiers lus."], counts.Select(p => p.Message));
            Assert.All(counts, p =>
            {
                Assert.Equal(CleanupZoneId.UserTemporaryFiles, p.ZoneId);
                Assert.Equal("Analyse", p.Step);
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static ActionPreview BravePlan(int count)
    {
        var targets = Enumerable.Range(0, count).Select(i => $@"C:\T\f_{i:x6}").ToArray();
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            parameters["Size:" + i] = "64";
            parameters["LastWriteUtc:" + i] = "2026-12-12T00:00:00.0000000+00:00";
        }
        return new("cleanup.zone.browserbravecache", "Cache Brave", RiskLevel.Low, targets, parameters,
            ["Suppression définitive."], false, false, Reversibility.None, []);
    }

    private static (CleanupZonePreview Normal, CleanupZonePreview Reinforced, CleanupZonePreview Personal) RiskZones()
    {
        var normal = Zone(CleanupZoneId.UserTemporaryFiles);
        var browser = Zone(CleanupZoneId.BrowserBraveCache);
        var reinforced = browser with { Definition = browser.Definition with { RequiresReinforcedConfirmation = true } };
        var personal = Zone(CleanupZoneId.BrowserChromeCache);
        return (normal, reinforced, personal with { Candidates = [personal.Candidates[0] with { IsPersonalFolder = true }] });
    }

    private static CleanupZonePreview Zone(CleanupZoneId id)
    {
        var definition = CleanupZoneCatalog.CreateDefault().Single(zone => zone.Id == id);
        var now = DateTimeOffset.UtcNow;
        return new(definition, now, 1, 1, 64, 0,
            [new CleanupCandidate(id, $@"C:\T\{id}.tmp", $"{id}.tmp", 64, now.AddDays(-3), true, null)], []);
    }

    // These lookups allow the test-only commit to compile against the unchanged base.
    private static IProgress<string> CreateProgress(Action<string> report, SynchronizationContext? context)
    {
        var type = typeof(CleanupSelectionAction).Assembly.GetType("Virgil.Core.Operations.LatestValueProgress`1");
        Assert.NotNull(type);
        return Assert.IsAssignableFrom<IProgress<string>>(Activator.CreateInstance(type.MakeGenericType(typeof(string)), report, context));
    }

    private static void OnContext(SynchronizationContext context, Action action)
    {
        var original = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try { action(); }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
    }

    private sealed class QueueContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();
        public int PostCount { get; private set; }

        public override void Post(SendOrPostCallback callback, object? state)
        {
            PostCount++;
            _queue.Enqueue((callback, state));
        }

        public void Drain()
        {
            while (_queue.TryDequeue(out var item)) item.Callback(item.State);
        }
    }

    private sealed class ProgressRecorder : IProgress<CleanupProgress>
    {
        public ConcurrentQueue<CleanupProgress> Values { get; } = new();
        public void Report(CleanupProgress value) => Values.Enqueue(value);
    }
}
