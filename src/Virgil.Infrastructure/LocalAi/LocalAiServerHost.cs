using Virgil.Core.LocalAi;

namespace Virgil.Infrastructure.LocalAi;

public sealed class LocalAiServerHost : IAsyncDisposable
{
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(10);
    private readonly string _runtimeDirectory;
    private readonly string _modelPath;
    private readonly ILocalAiProcessLauncher _launcher;
    private readonly Func<int> _pickPort;
    private readonly Func<int, string, LocalAiHttpClient> _clientFactory;
    private readonly TimeSpan _startupTimeout;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Session? _session;

    private sealed record Session(ILocalAiProcess Process, LocalAiHttpClient Client);

    public LocalAiServerHost(string runtimeDirectory, string modelPath)
        : this(runtimeDirectory, modelPath, new LocalAiProcessLauncher(), LocalAiPorts.PickEphemeral,
            (port, key) => new LocalAiHttpClient(port, key), TimeSpan.FromSeconds(180))
    {
    }

    public LocalAiServerHost(string runtimeDirectory, string modelPath, ILocalAiProcessLauncher launcher,
        Func<int> pickPort, Func<int, string, LocalAiHttpClient> clientFactory, TimeSpan startupTimeout)
    {
        _runtimeDirectory = runtimeDirectory ?? throw new ArgumentNullException(nameof(runtimeDirectory));
        _modelPath = modelPath ?? throw new ArgumentNullException(nameof(modelPath));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _pickPort = pickPort ?? throw new ArgumentNullException(nameof(pickPort));
        _clientFactory = clientFactory ?? throw new ArgumentNullException(nameof(clientFactory));
        _startupTimeout = startupTimeout;
    }

    public bool IsRunning => _session is { Process.HasExited: false };

    public async Task<LocalAiServerFailure> StartAsync(CancellationToken ct)
    {
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await StartUnderLockAsync(ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return LocalAiServerFailure.Cancelled;
        }
        catch (Exception)
        {
            // A launch or transport exception may include the server arguments.
            return ct.IsCancellationRequested ? LocalAiServerFailure.Cancelled : LocalAiServerFailure.StartFailed;
        }
    }

    private async Task<LocalAiServerFailure> StartUnderLockAsync(CancellationToken ct)
    {
        if (IsRunning)
        {
            return LocalAiServerFailure.None;
        }

        await StopUnderLockAsync(default).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var executable = Path.Combine(_runtimeDirectory, LocalAiServerArguments.ServerFileName);
        if (!File.Exists(executable))
        {
            return LocalAiServerFailure.RuntimeMissing;
        }
        if (!File.Exists(_modelPath))
        {
            return LocalAiServerFailure.ModelMissing;
        }

        ILocalAiProcess? process = null;
        LocalAiHttpClient? client = null;
        try
        {
            var port = _pickPort();
            var key = LocalAiServerArguments.NewApiKey();
            process = _launcher.Start(executable, LocalAiServerArguments.Build(_modelPath, port, key));
            ct.ThrowIfCancellationRequested();
            client = _clientFactory(port, key);
            var ready = await client.WaitUntilHealthyAsync(_startupTimeout, () => process.HasExited, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                return LocalAiServerFailure.StartFailed;
            }
            if (!ready)
            {
                return LocalAiServerFailure.NotReady;
            }

            _session = new Session(process, client);
            return LocalAiServerFailure.None;
        }
        finally
        {
            if (_session is null && process is not null)
            {
                // Startup cancellation still gives shutdown its own time budget.
                await ShutdownAsync(process, client, default).ConfigureAwait(false);
            }
        }
    }

    public async Task<LocalAiAnswer> AskAsync(IReadOnlyList<LocalAiChatMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        try
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return _session is { Process.HasExited: false } session
                    ? await session.Client.AskAsync(messages, ct).ConfigureAwait(false)
                    : Failed(LocalAiServerFailure.NotRunning);
            }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failed(LocalAiServerFailure.Cancelled);
        }
    }

    /// <summary>Stops the local server and releases the job and HTTP client.</summary>
    /// <remarks>
    /// Await this method before updating any file in <c>runtime\</c>.
    /// Shutdown waits up to ten seconds for the process after requesting termination.
    /// </remarks>
    /// <param name="ct">Cancels the wait for the lifecycle lock or for process exit.</param>
    public async Task StopAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopUnderLockAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task StopUnderLockAsync(CancellationToken ct)
    {
        var session = _session;
        _session = null;
        if (session is not null)
        {
            await ShutdownAsync(session.Process, session.Client, ct).ConfigureAwait(false);
        }
    }

    private static async Task ShutdownAsync(ILocalAiProcess process, LocalAiHttpClient? client, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ExitTimeout);
        try
        {
            process.Kill();
            await process.WaitForExitAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            // Closing the Windows job also terminates processes still in the job.
        }
        finally
        {
            try
            {
                await process.DisposeAsync().ConfigureAwait(false);
            }
            finally { client?.Dispose(); }
        }
    }

    /// <summary>Waits for the lifecycle lock and stops the server with its own shutdown deadline.</summary>
    public async ValueTask DisposeAsync()
    {
        // Allow an in-flight call to leave the gate before starting the shutdown deadline.
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var timeout = new CancellationTokenSource(ExitTimeout);
            await StopUnderLockAsync(timeout.Token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static LocalAiAnswer Failed(LocalAiServerFailure failure) => new(failure, null, LocalAiServerMessages.For(failure));
}
