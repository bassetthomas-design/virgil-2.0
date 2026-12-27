using System.Diagnostics;
using Virgil.Contracts;
using Virgil.Core.Interventions;
using Virgil.Core.Processes;
using Xunit;

namespace Virgil.Tests;

public sealed class LotRS1ExplorerRestartTests
{
    [Fact]
    public async Task StopsOnlyRealExplorerInTheCurrentSessionAndDoesNotLaunchAfterAutomaticRestart()
    {
        var fixture = new Fixture();
        fixture.Active.AddRange([
            new(1), new(2, Name: "Explorer", Path: Fixture.ExplorerPath.ToUpperInvariant()),
            new(3, Session: 2), new(4, Path: Path.Combine(Fixture.WindowsDirectory, "other.exe")),
            new(5, Name: "other"), new(6, Session: null), new(7, Path: null)
        ]);
        fixture.AfterStop = _ =>
        {
            if (fixture.Stopped.Count == 2)
                fixture.Active.Add(new(8));
        };

        var outcome = await fixture.Restart();

        Assert.Equal(new[] { 1, 2 }, fixture.Stopped);
        Assert.Empty(fixture.Runner.Requests);
        Assert.Equal(InterventionStatus.Completed, outcome.Status);
        Assert.Equal("Explorer avant : 2, après : 1.", outcome.SummaryOutput);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchesOnceAndRecognizesTheReplacementIncludingPidReuse(bool reusePid)
    {
        var fixture = new Fixture();
        fixture.Active.Add(new(10, Generation: 1));
        fixture.Active.Add(new(11, Session: 2));
        fixture.Runner.OnLaunch = () => fixture.Active.Add(new(reusePid ? 10 : 12, Generation: 2));

        var outcome = await fixture.Restart();

        Assert.Equal(10, Assert.Single(fixture.Stopped));
        Assert.Equal("explorer.exe", Assert.Single(fixture.Runner.Requests).FileName);
        Assert.Equal(InterventionStatus.Completed, outcome.Status);
        Assert.Equal("Explorer avant : 1, après : 1.", outcome.SummaryOutput);
    }

    [Fact]
    public async Task OldExplorerStillActivePreventsSuccessEvenWithANewExplorer()
    {
        var fixture = new Fixture();
        fixture.Active.AddRange([new(1), new(2)]);
        fixture.BeforeStop = id =>
        {
            if (id == 1)
                throw new UnauthorizedAccessException();
        };
        fixture.AfterStop = _ => fixture.Active.Add(new(3));

        var outcome = await fixture.Restart();

        Assert.Equal(new[] { 1, 2 }, fixture.Stopped);
        Assert.Empty(fixture.Runner.Requests);
        Assert.Equal(InterventionStatus.PartialFailure, outcome.Status);
        Assert.Equal("L'ancien Explorer est toujours actif.", outcome.ReadableError);
    }

    [Fact]
    public async Task OnlyAnEligibleExplorerCountsAfterLaunch()
    {
        var fixture = new Fixture();
        fixture.Runner.OnLaunch = () => fixture.Active.Add(new(1, Session: 2));

        var outcome = await fixture.Restart();

        Assert.Equal(InterventionStatus.PartialFailure, outcome.Status);
        Assert.Equal("Explorer avant : 0, après : 0.", outcome.SummaryOutput);
        Assert.Equal("Explorer n'a pas été détecté après relance.", outcome.ReadableError);
        Assert.Single(fixture.Runner.Requests);
    }

    [Fact]
    public async Task OnlyDeletesTopLevelIconCacheFilesAndContinuesPastALockedEntry()
    {
        var fixture = new Fixture();
        fixture.AddCacheEntries("iconcache_32.db", "ICONCACHE_48.db", "thumbcache_32.db", "personal.txt");
        fixture.CacheEntries.Add("iconcache_folder", FileAttributes.Directory);
        fixture.OnDelete = file =>
        {
            if (file == "iconcache_32.db")
                throw new IOException("locked");
        };
        fixture.Runner.OnLaunch = () => fixture.Active.Add(new(1));

        var outcome = await fixture.Restart();

        Assert.Equal(new[] { "ICONCACHE_48.db", "iconcache_32.db" }, fixture.DeleteAttempts.Order(StringComparer.Ordinal));
        Assert.Single(fixture.Runner.Requests);
        Assert.Equal(InterventionStatus.Completed, outcome.Status);
        Assert.EndsWith("Fichiers de cache non supprimés : 1.", outcome.SummaryOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DoesNotEnumerateACacheDirectoryUnderAJunction()
    {
        var fixture = new Fixture { Junction = Path.GetDirectoryName(Fixture.CacheDirectory) };
        fixture.AddCacheEntries("iconcache_32.db");
        fixture.Runner.OnLaunch = () => fixture.Active.Add(new(1));

        var outcome = await fixture.Restart();

        Assert.False(fixture.CacheWasEnumerated);
        Assert.Empty(fixture.DeleteAttempts);
        Assert.Equal(InterventionStatus.Completed, outcome.Status);
    }

    [Fact]
    public async Task UnexpectedCacheErrorStillRestoresExplorer()
    {
        var fixture = new Fixture();
        fixture.Active.Add(new(1));
        fixture.AddCacheEntries("iconcache_32.db");
        fixture.OnDelete = _ => throw new InvalidOperationException();
        fixture.Runner.OnLaunch = () => fixture.Active.Add(new(2));

        var outcome = await fixture.Restart();

        Assert.Single(fixture.Stopped);
        Assert.Single(fixture.DeleteAttempts);
        Assert.Single(fixture.Runner.Requests);
        Assert.Equal(InterventionStatus.Failed, outcome.Status);
        Assert.Equal("Relance Explorer impossible.", outcome.ReadableError);
        Assert.Equal("Explorer avant : 1, après : 1.", outcome.SummaryOutput);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOnlyRestoresExplorerIfTheOperationAlreadyStarted(bool beforeStop)
    {
        var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        fixture.Active.Add(new(1));
        fixture.AddCacheEntries("iconcache_32.db");
        fixture.Runner.OnLaunch = () => fixture.Active.Add(new(2));
        if (beforeStop)
            cancellation.Cancel();
        else
            fixture.AfterStop = _ => cancellation.Cancel();

        var outcome = await fixture.Restart(cancellation.Token);

        Assert.Equal(InterventionStatus.Cancelled, outcome.Status);
        Assert.Equal("Relance Explorer annulée avant exécution complète.", outcome.ReadableError);
        Assert.Empty(fixture.DeleteAttempts);
        if (beforeStop)
        {
            Assert.Empty(fixture.Stopped);
            Assert.Empty(fixture.Runner.Requests);
        }
        else
        {
            Assert.Single(fixture.Stopped);
            Assert.Single(fixture.Runner.Requests);
            Assert.True(Assert.Single(fixture.Runner.Tokens).CanBeCanceled);
            Assert.NotEqual(cancellation.Token, fixture.Runner.Tokens[0]);
            Assert.Equal("Explorer avant : 1, après : 1.", outcome.SummaryOutput);
        }
    }

    private sealed record Entry(int Id, int? Session = 1, string Name = "explorer",
        string? Path = "", int Generation = 0);

    private sealed class Fixture
    {
        public static string WindowsDirectory => AppContext.BaseDirectory;
        public static string ExplorerPath => Path.Combine(WindowsDirectory, "explorer.exe");
        public static string CacheDirectory => Path.Combine(AppContext.BaseDirectory, "cache");
        public Dictionary<string, FileAttributes> CacheEntries { get; } = new(StringComparer.Ordinal);
        public string? Junction { get; init; }
        public bool CacheWasEnumerated { get; private set; }
        public List<Entry> Active { get; } = [];
        public List<int> Stopped { get; } = [];
        public List<string> DeleteAttempts { get; } = [];
        public Action<int>? BeforeStop { get; set; }
        public Action<int>? AfterStop { get; set; }
        public Action<string>? OnDelete { get; set; }
        public FakeRunner Runner { get; } = new();

        public Task<InterventionExecutionResult> Restart(CancellationToken token = default)
        {
            var entries = new Dictionary<Process, Entry>();
            var restarter = new ExplorerRestarter(
                name =>
                {
                    Assert.Equal("explorer", name);
                    entries.Clear();
                    foreach (var entry in Active)
                        entries.Add(new Process(), entry);
                    return [.. entries.Keys];
                },
                Runner,
                currentSession: () => 1,
                processIdentity: handle => (entries[handle].Id, entries[handle].Name),
                processSession: handle => entries[handle].Session ?? throw new UnauthorizedAccessException(),
                processPath: handle => entries[handle].Path is "" ? ExplorerPath : entries[handle].Path,
                processStart: handle => DateTime.UnixEpoch.AddSeconds(entries[handle].Generation),
                stop: (handle, _, _, _) =>
                {
                    var entry = entries[handle];
                    Stopped.Add(entry.Id);
                    BeforeStop?.Invoke(entry.Id);
                    Active.Remove(entry);
                    AfterStop?.Invoke(entry.Id);
                },
                cacheDirectory: () => CacheDirectory,
                deleteFile: path =>
                {
                    var name = Path.GetFileName(path);
                    DeleteAttempts.Add(name);
                    OnDelete?.Invoke(name);
                },
                delay: (_, cancellation) =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                },
                windowsDirectory: () => WindowsDirectory,
                fileAttributes: path =>
                {
                    if (path == Junction)
                        return FileAttributes.Directory | FileAttributes.ReparsePoint;
                    return CacheEntries.GetValueOrDefault(Path.GetFileName(path), FileAttributes.Directory);
                },
                cacheEntries: directory =>
                {
                    Assert.Equal(CacheDirectory, directory);
                    CacheWasEnumerated = true;
                    return CacheEntries.Keys.Select(name => Path.Combine(directory, name));
                });

            return restarter.RestartAsync(new InterventionDiagnostic
            {
                Definition = new InterventionCatalog().Get(InterventionId.RestartExplorer),
                IsAvailable = true,
                Status = InterventionStatus.Available,
                StateBefore = "Test"
            }, token);
        }

        public void AddCacheEntries(params string[] names)
        {
            foreach (var name in names)
                CacheEntries.Add(name, FileAttributes.Normal);
        }
    }

    private sealed class FakeRunner : IProcessRunner
    {
        public List<ProcessLaunchRequest> Requests { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];
        public Action? OnLaunch { get; set; }

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<ProcessLaunchResult> LaunchAsync(ProcessLaunchRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            Tokens.Add(cancellationToken);
            OnLaunch?.Invoke();
            return Task.FromResult(new ProcessLaunchResult(true, null));
        }
    }
}
