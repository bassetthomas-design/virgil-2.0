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
    IReportSanitizer? sanitizer = null) : ILocalAiCoordinator
{
    private const int MaxConversationExchanges = 3;
    private const int MaxConversationCharacters = 3_000;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _requestLock = new();
    private readonly object _conversationLock = new();
    private readonly List<LocalAiConversationExchange> _conversation = [];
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

    public LocalAiStateSnapshot GetSnapshot()
    {
        var current = settings.Current;
        var folder = current.ModelFolder is { Length: > 0 } custom ? custom : settings.DefaultModelFolder;
        var facts = probe(folder);
        var reachable = facts.FolderReachable && Directory.Exists(folder);
        return new(current.Enabled, folder, LocalAiPrecheck.Evaluate(facts),
            reachable && File.Exists(Path.Combine(RuntimeDirectory(folder), LocalAiServerArguments.ServerFileName)),
            reachable && File.Exists(ModelPath(folder)),
            _session?.IsRunning == true,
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
        finally { _gate.Release(); }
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
        finally { _gate.Release(); }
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
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new(LocalAiDownloadFailure.Cancelled, false, null, DownloadCancelled);
        }
    }

    public async Task<LocalAiAssistantReply> AskAsync(string question, CancellationToken ct)
    {
        long version;
        lock (_requestLock) { version = _stopVersion; }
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
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException)
        {
            return Rejected(LocalAiServerMessages.Cancelled, LocalAiServerFailure.Cancelled);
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
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await EnterForStopAsync(default).ConfigureAwait(false);
        try
        {
            _disposed = true;
            await StopSessionAsync(default).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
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

    private async Task StopSessionAsync(CancellationToken ct)
    {
        var session = _session;
        if (session is null)
            return;
        _session = null;
        try { await session.StopAsync(ct).ConfigureAwait(false); }
        finally { await session.DisposeAsync().ConfigureAwait(false); }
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
