using System.Net.Http;
using Virgil.Core.LocalAi;
using Virgil.Core.Reports;
using static Virgil.Core.LocalAi.LocalAiCoordinatorMessages;

namespace Virgil.Infrastructure.LocalAi;

public sealed class LocalAiCoordinator(
    JsonLocalAiSettingsStore settings,
    IReportHistoryService history,
    Func<string, LocalAiStorageFacts> probe,
    Func<string, LocalAiArtifact, IProgress<LocalAiDownloadProgress>?, CancellationToken, Task<LocalAiDownloadResult>> downloadArtifact,
    Func<string, string, ILocalAiRuntimeSession> createSession,
    IReportSanitizer? sanitizer = null,
    TimeSpan? idleTimeout = null, TimeProvider? timeProvider = null) : ILocalAiCoordinator
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(10);
    private const int MaxConversationExchanges = 3;
    private const int MaxConversationCharacters = 3_000;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _requestLock = new();
    private readonly object _conversationLock = new();
    private readonly List<LocalAiConversationExchange> _conversation = [];
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
    private readonly CancellationTokenSource _idleShutdown = new();
    private ITimer? _idleTimer;
    private long? _idleArmedAt;
    private long _activityVersion;
    private int _pendingQuestions;
    private bool _publishedServerRunning;
    private long _conversationVersion;
    private CancellationTokenSource? _question;
    private long _stopVersion;
    private volatile ILocalAiRuntimeSession? _session;
    private bool _disposed;

    public LocalAiCoordinator(JsonLocalAiSettingsStore settings, IReportHistoryService history)
        : this(settings, history, new WindowsLocalAiStorageProbe().Read, FetchArtifactAsync,
            (runtime, model) => new RuntimeSession(new LocalAiServerHost(runtime, model)))
    {
    }

    public bool IsServerRunning => _session?.IsRunning == true;
    public event EventHandler? ServerStateChanged;

    public LocalAiStateSnapshot GetSnapshot()
    {
        var current = settings.Current;
        var folder = current.ModelFolder is { Length: > 0 } custom ? custom : settings.DefaultModelFolder;
        var facts = probe(folder);
        var reachable = facts.FolderReachable && Directory.Exists(folder);
        return new(current.Enabled, folder, LocalAiPrecheck.Evaluate(facts),
            reachable && File.Exists(Path.Combine(RuntimeDirectory(folder), LocalAiServerArguments.ServerFileName)),
            reachable && File.Exists(ModelPath(folder)),
            IsServerRunning,
            facts.DriveRoot, facts.IsRemovableDrive, facts.FileSystem, facts.FreeBytes,
            IsDefaultFolder(folder));
    }

    private bool IsDefaultFolder(string folder)
    {
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.DefaultModelFolder)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    public async Task<LocalAiStateSnapshot> SetEnabledAsync(bool enabled, CancellationToken ct)
    {
        await (enabled ? _gate.WaitAsync(ct) : EnterForStopAsync(ct)).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (enabled)
            {
                var snapshot = GetSnapshot();
                if (!snapshot.Precheck.CanActivate || !snapshot.IsRuntimeInstalled || !snapshot.IsModelInstalled)
                    return snapshot;
            }

            if (!enabled)
                await StopSessionAsync(ct).ConfigureAwait(false);

            if (settings.Current.Enabled != enabled)
                await settings.SaveAsync(settings.Current with { Enabled = enabled }, ct).ConfigureAwait(false);
            return GetSnapshot();
        }
        finally { ReleaseAndPublishServerState(); }
    }

    public async Task<LocalAiStateSnapshot> SetModelFolderAsync(string? folder, CancellationToken ct)
    {
        folder = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        await EnterForStopAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await StopSessionAsync(ct).ConfigureAwait(false);
            if (settings.Current.ModelFolder != folder)
                await settings.SaveAsync(settings.Current with { ModelFolder = folder }, ct).ConfigureAwait(false);
            return GetSnapshot();
        }
        finally { ReleaseAndPublishServerState(); }
    }

    public async Task<LocalAiDownloadResult> InstallAsync(bool explicitDownloadConsent,
        IProgress<LocalAiDownloadProgress>? progress, CancellationToken ct)
    {
        if (!explicitDownloadConsent)
            return new(LocalAiDownloadFailure.HostNotAllowed, false, null, ConsentRequired);

        try
        {
            await EnterForStopAsync(ct).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var snapshot = GetSnapshot();
                if (!snapshot.Precheck.CanActivate)
                    return new(LocalAiDownloadFailure.FileSystemError, false, null, snapshot.Precheck.Message);
                await StopSessionAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var runtime = await downloadArtifact(snapshot.ModelFolder, LocalAiArtifact.Runtime, progress, ct)
                    .ConfigureAwait(false);
                if (!runtime.Succeeded)
                    return runtime;

                ct.ThrowIfCancellationRequested();
                var model = await downloadArtifact(snapshot.ModelFolder, LocalAiArtifact.Model, progress, ct)
                    .ConfigureAwait(false);
                return model.Succeeded ? model with { Message = DownloadReady } : model;
            }
            finally { ReleaseAndPublishServerState(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new(LocalAiDownloadFailure.Cancelled, false, null, DownloadCancelled);
        }
    }

    public async Task<LocalAiAssistantReply> AskAsync(string question, CancellationToken ct)
    {
        long version;
        lock (_requestLock)
        {
            version = _stopVersion;
            _activityVersion++;
            _pendingQuestions++;
            DisarmIdleTimer();
        }
        long conversationVersion;
        lock (_conversationLock) { conversationVersion = _conversationVersion; }

        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!settings.Current.Enabled)
                    return Rejected(ModuleDisabled);
                if (string.IsNullOrWhiteSpace(question))
                    return Rejected(LocalAiAssistantService.EmptyQuestionMessage, reason: LocalAiFilterReason.Empty);
                question = question.Trim();
                if (question.Length > MaxQuestionLength)
                    return Rejected(QuestionTooLong);

                using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
                lock (_requestLock)
                {
                    if (version != _stopVersion)
                        return Rejected(LocalAiServerMessages.Cancelled, LocalAiServerFailure.Cancelled);
                    _question = request;
                }

                try { return await AskUnderGateAsync(question, conversationVersion, request.Token).ConfigureAwait(false); }
                finally
                {
                    lock (_requestLock) { _question = null; }
                }
            }
            finally { ReleaseAndPublishServerState(); }
        }
        catch (OperationCanceledException)
        {
            return Rejected(LocalAiServerMessages.Cancelled, LocalAiServerFailure.Cancelled);
        }
        finally
        {
            lock (_requestLock)
            {
                if (--_pendingQuestions == 0 && !_disposed && IsServerRunning)
                {
                    _idleTimer ??= _clock.CreateTimer(state => { _ = StopWhenIdleAsync(); }, null,
                        Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                    _activityVersion++;
                    _idleArmedAt = _clock.GetTimestamp();
                    _idleTimer.Change(_idleTimeout, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    private async Task<LocalAiAssistantReply> AskUnderGateAsync(
        string question, long conversationVersion, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var snapshot = GetSnapshot();
        if (!snapshot.IsRuntimeInstalled || !snapshot.IsModelInstalled)
        {
            await StopSessionAsync(ct).ConfigureAwait(false);
            return Rejected(FolderMissing, snapshot.IsRuntimeInstalled
                ? LocalAiServerFailure.ModelMissing : LocalAiServerFailure.RuntimeMissing);
        }

        var folder = Path.GetFullPath(snapshot.ModelFolder);
        var session = _session ??= createSession(RuntimeDirectory(folder), ModelPath(folder));
        if (!session.IsRunning)
        {
            var failure = await session.StartAsync(ct).ConfigureAwait(false);
            if (failure is LocalAiServerFailure.RuntimeMissing or LocalAiServerFailure.ModelMissing)
            {
                await StopSessionAsync(ct).ConfigureAwait(false);
                return Rejected(FolderMissing, failure);
            }
            if (failure != LocalAiServerFailure.None)
                return Rejected(LocalAiServerMessages.For(failure), failure);
        }

        ct.ThrowIfCancellationRequested();
        var loaded = await history.LoadAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var reports = loaded.Index.Reports.OrderByDescending(report => report.Date).ToList();
        if (reports.Count == 0 && loaded.Errors.Count > 0)
            return Rejected(ReportsUnreadable);

        LocalAiConversationExchange[] previousTurns;
        lock (_conversationLock)
        {
            previousTurns = conversationVersion == _conversationVersion ? _conversation.ToArray() : [];
        }

        var reply = await new LocalAiAssistantService(session, sanitizer).AskAsync(reports, question, ct, previousTurns)
            .ConfigureAwait(false);
        lock (_conversationLock)
        {
            ct.ThrowIfCancellationRequested();
            if (reply.Succeeded && conversationVersion == _conversationVersion)
            {
                _conversation.Add(new(question, reply.Text));
                while (_conversation.Count > MaxConversationExchanges ||
                       _conversation.Sum(turn => (long)turn.Question.Length + turn.Answer.Length) > MaxConversationCharacters)
                {
                    _conversation.RemoveAt(0);
                }
            }
        }
        return reply;
    }

    public void ClearConversation()
    {
        lock (_conversationLock)
        {
            _conversation.Clear();
            // Invalidate queued and in-flight questions from the previous conversation.
            _conversationVersion++;
        }
    }

    public async Task<LocalAiReportAvailability> GetReportAvailabilityAsync(CancellationToken ct)
    {
        var loaded = await history.LoadAsync(ct).ConfigureAwait(false);
        var count = loaded.Index.Reports.Count;
        return new(count, count == 0 && loaded.Errors.Count > 0);
    }

    public async Task StopServerAsync(CancellationToken ct)
    {
        await EnterForStopAsync(ct).ConfigureAwait(false);
        try { await StopSessionAsync(ct).ConfigureAwait(false); }
        finally { ReleaseAndPublishServerState(); }
    }

    public async ValueTask DisposeAsync()
    {
        await EnterForStopAsync(default).ConfigureAwait(false);
        try
        {
            lock (_requestLock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                DisarmIdleTimer();
                _idleShutdown.Cancel();
                _idleShutdown.Dispose();
                _idleTimer?.Dispose();
            }
            await StopSessionAsync(default).ConfigureAwait(false);
        }
        finally { ReleaseAndPublishServerState(); }
    }

    private void DisarmIdleTimer()
    {
        if (_idleArmedAt is null)
            return;
        _idleArmedAt = null;
        _idleTimer!.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private async Task StopWhenIdleAsync()
    {
        try
        {
            long version;
            Task enter;
            lock (_requestLock)
            {
                // A callback queued before a timer change may run during a later arm.
                if (_idleArmedAt is not long armedAt)
                    return;
                var remaining = _idleTimeout - _clock.GetElapsedTime(armedAt);
                if (remaining > TimeSpan.Zero)
                {
                    _activityVersion++;
                    _idleTimer!.Change(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)),
                        Timeout.InfiniteTimeSpan);
                    return;
                }
                version = _activityVersion;
                enter = _gate.WaitAsync(_idleShutdown.Token);
            }
            await enter.ConfigureAwait(false);
            try { await StopSessionAsync(default, version).ConfigureAwait(false); }
            finally { ReleaseAndPublishServerState(); }
        }
        catch (Exception) { }
    }

    private Task EnterForStopAsync(CancellationToken ct)
    {
        lock (_requestLock)
        {
            // Invalidate queued questions, including one that has the gate but has yet to publish its token.
            _stopVersion++;
            _question?.Cancel();
            return _gate.WaitAsync(ct);
        }
    }

    private async Task StopSessionAsync(CancellationToken ct, long? idleVersion = null)
    {
        ILocalAiRuntimeSession? session;
        lock (_requestLock)
        {
            if (idleVersion is long version && (_disposed || _pendingQuestions != 0 ||
                _idleArmedAt is null || version != _activityVersion || !IsServerRunning))
                return;

            DisarmIdleTimer();
            session = _session;
            _session = null;
        }
        if (session is null)
            return;
        try { await session.StopAsync(ct).ConfigureAwait(false); }
        finally { await session.DisposeAsync().ConfigureAwait(false); }
    }

    private void ReleaseAndPublishServerState()
    {
        var running = IsServerRunning;
        var handlers = running != _publishedServerRunning ? ServerStateChanged : null;
        _publishedServerRunning = running;
        _gate.Release();

        if (handlers is null)
            return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try { handler(this, EventArgs.Empty); }
            catch (Exception) { }
        }
    }

    private static LocalAiAssistantReply Rejected(string message, LocalAiServerFailure failure = LocalAiServerFailure.None,
        LocalAiFilterReason reason = LocalAiFilterReason.None) => new(false, message, failure, reason);

    private static async Task<LocalAiDownloadResult> FetchArtifactAsync(string folder, LocalAiArtifact artifact,
        IProgress<LocalAiDownloadProgress>? progress, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        return await new LocalAiDownloader(client, folder).EnsureAsync(artifact, progress, ct).ConfigureAwait(false);
    }

    private static string RuntimeDirectory(string folder) => Path.Combine(folder, "runtime");
    private static string ModelPath(string folder) => Path.Combine(folder, LocalAiPins.ModelFileName);

    private sealed class RuntimeSession(LocalAiServerHost host) : ILocalAiRuntimeSession
    {
        public bool IsRunning => host.IsRunning;
        public Task<LocalAiServerFailure> StartAsync(CancellationToken ct) => host.StartAsync(ct);
        public Task StopAsync(CancellationToken ct) => host.StopAsync(ct);
        public ValueTask DisposeAsync() => host.DisposeAsync();
        public Task<LocalAiAnswer> AskAsync(IReadOnlyList<LocalAiChatMessage> messages, CancellationToken ct) =>
            host.AskAsync(messages, ct);
    }
}
