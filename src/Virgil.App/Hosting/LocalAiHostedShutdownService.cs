using Microsoft.Extensions.Hosting;
using Virgil.Core.LocalAi;

namespace Virgil.App.Hosting;

public sealed class LocalAiHostedShutdownService(ILocalAiCoordinator coordinator) : IHostedService
{
    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        var shutdown = coordinator is HostedLocalAiCoordinator owned
            ? owned.BeginShutdown(token)
            : Task.Run(() => coordinator.StopServerAsync(token));

        try { await shutdown.WaitAsync(token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { }
    }
}

internal sealed class HostedLocalAiCoordinator(ILocalAiCoordinator inner) : ILocalAiCoordinator
{
    private Task? _shutdown;
    public bool IsServerRunning => inner.IsServerRunning;
    public event EventHandler? ServerStateChanged
    {
        add => inner.ServerStateChanged += value;
        remove => inner.ServerStateChanged -= value;
    }

    public LocalAiStateSnapshot GetSnapshot() => inner.GetSnapshot();
    public Task<LocalAiStateSnapshot> SetEnabledAsync(bool enabled, CancellationToken ct) => inner.SetEnabledAsync(enabled, ct);
    public Task<LocalAiStateSnapshot> SetModelFolderAsync(string? folder, CancellationToken ct) => inner.SetModelFolderAsync(folder, ct);
    public Task<LocalAiDownloadResult> InstallAsync(bool explicitDownloadConsent, IProgress<LocalAiDownloadProgress>? progress, CancellationToken ct) =>
        inner.InstallAsync(explicitDownloadConsent, progress, ct);
    public Task<LocalAiUninstallResult> UninstallAsync(CancellationToken ct) => inner.UninstallAsync(ct);
    public Task<LocalAiAssistantReply> AskAsync(string question, CancellationToken ct) => inner.AskAsync(question, ct);
    public void ClearConversation() => inner.ClearConversation();
    public Task<LocalAiReportAvailability> GetReportAvailabilityAsync(CancellationToken ct) =>
        inner.GetReportAvailabilityAsync(ct);
    public Task StopServerAsync(CancellationToken ct) => inner.StopServerAsync(ct);
    internal Task BeginShutdown(CancellationToken ct) => _shutdown ??= Task.Run(async () =>
    {
        try { await StopServerAsync(ct).ConfigureAwait(false); }
        finally { await inner.DisposeAsync().ConfigureAwait(false); }
    });
    public ValueTask DisposeAsync() => _shutdown is null ? inner.DisposeAsync() : ValueTask.CompletedTask;
}
