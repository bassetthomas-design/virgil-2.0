using System.ComponentModel;
using System.Diagnostics;
using Virgil.Core.Processes;
using Virgil.Contracts;

namespace Virgil.Core.Interventions;

public sealed class ExplorerRestarter : IExplorerRestarter
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);
    private readonly Func<string, Process[]> _processProvider;
    private readonly IProcessRunner _runner;
    private readonly Func<int> _currentSession;
    private readonly Func<Process, (int Pid, string Name)> _processIdentity;
    private readonly Func<Process, int> _processSession;
    private readonly Func<Process, string?> _processPath;
    private readonly Func<Process, DateTime?> _processStart;
    private readonly Action<Process, DateTime?, int, string> _stop;
    private readonly Func<string?> _cacheDirectory;
    private readonly Action<string> _deleteFile;
    private readonly Func<string, FileAttributes> _fileAttributes;
    private readonly Func<string, IEnumerable<string>> _cacheEntries;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<string> _windowsDirectory;

    public ExplorerRestarter(
        Func<string, Process[]> processProvider,
        IProcessRunner runner,
        Func<int>? currentSession = null,
        Func<Process, (int Pid, string Name)>? processIdentity = null,
        Func<Process, int>? processSession = null,
        Func<Process, string?>? processPath = null,
        Func<Process, DateTime?>? processStart = null,
        Action<Process, DateTime?, int, string>? stop = null,
        Func<string?>? cacheDirectory = null,
        Action<string>? deleteFile = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<string>? windowsDirectory = null,
        Func<string, FileAttributes>? fileAttributes = null,
        Func<string, IEnumerable<string>>? cacheEntries = null)
    {
        _processProvider = processProvider;
        _runner = runner;
        _currentSession = currentSession ?? CurrentSession;
        _processIdentity = processIdentity ?? (process => (process.Id, process.ProcessName));
        _processSession = processSession ?? (process => process.SessionId);
        _processPath = processPath ?? (process => process.MainModule?.FileName);
        _processStart = processStart ?? (process => process.StartTime);
        _stop = stop ?? StopExplorer;
        _cacheDirectory = cacheDirectory ?? DefaultIconCacheDirectory;
        _deleteFile = deleteFile ?? DeleteIconCacheFile;
        _fileAttributes = fileAttributes ?? File.GetAttributes;
        _cacheEntries = cacheEntries ?? Directory.EnumerateFileSystemEntries;
        _delay = delay ?? Task.Delay;
        _windowsDirectory = windowsDirectory ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.Windows));
    }

    public async Task<InterventionExecutionResult> RestartAsync(
        InterventionDiagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.Now;
        Observation[] targets = [];
        Observation[] after = [];
        var status = InterventionStatus.Completed;
        var recoveryRequired = false;
        var launchAttempted = false;
        var waitingAfterLaunch = false;
        var missedFiles = 0;
        var session = 0;
        var explorerPath = string.Empty;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            session = _currentSession();
            explorerPath = Path.Combine(_windowsDirectory(), "explorer.exe");
            if (!Path.IsPathFullyQualified(explorerPath))
                throw new InvalidOperationException();

            Observe(session, explorerPath, initial =>
            {
                targets = initial.Where(item => item.Eligible).ToArray();
                cancellationToken.ThrowIfCancellationRequested();
                recoveryRequired = targets.Length == 0;
                foreach (var target in targets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    recoveryRequired = true;
                    try { _stop(target.Process, target.StartedAt, session, explorerPath); }
                    catch (Exception ex)
                    {
                        if (!ProcessUnavailable(ex))
                            status = InterventionStatus.Failed;
                    }
                }
            });

            if (targets.Length > 0)
                await PollAsync(session, explorerPath, current => !HasOldExplorer(current, targets), cancellationToken)
                    .ConfigureAwait(false);
            missedFiles = ClearIconCache(cancellationToken);
            await EnsureExplorerAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            status = InterventionStatus.Cancelled;
        }
        catch
        {
            status = InterventionStatus.Failed;
        }
        finally
        {
            if (recoveryRequired)
            {
                using var recovery = new CancellationTokenSource();
                try
                {
                    if (!launchAttempted)
                        await EnsureExplorerAsync(recovery.Token).ConfigureAwait(false);
                    else if (waitingAfterLaunch)
                        after = await PollAsync(session, explorerPath, HasEligibleExplorer, recovery.Token)
                            .ConfigureAwait(false);
                    else
                        after = Observe(session, explorerPath);
                }
                catch
                {
                    status = InterventionStatus.Failed;
                }
            }
        }

        if (cancellationToken.IsCancellationRequested)
            status = InterventionStatus.Cancelled;
        var afterCount = after.Count(item => item.Eligible);
        if (status == InterventionStatus.Completed && (afterCount == 0 || HasOldExplorer(after, targets)))
            status = InterventionStatus.PartialFailure;

        var error = status switch
        {
            InterventionStatus.Cancelled => "Relance Explorer annulée avant exécution complète.",
            InterventionStatus.Failed => "Relance Explorer impossible.",
            InterventionStatus.PartialFailure when afterCount == 0 => "Explorer n'a pas été détecté après relance.",
            InterventionStatus.PartialFailure => "L'ancien Explorer est toujours actif.",
            _ => null
        };
        var summary = $"Explorer avant : {targets.Length}, après : {afterCount}.";
        if (missedFiles > 0)
            summary += $" Fichiers de cache non supprimés : {missedFiles}.";

        return new InterventionExecutionResult
        {
            Action = diagnostic.Definition,
            StartedAt = startedAt,
            FinishedAt = DateTimeOffset.Now,
            ExitCode = status is InterventionStatus.Completed ? 0 : -1,
            Status = status,
            SummaryOutput = summary,
            ReadableError = error,
            StateBefore = diagnostic.StateBefore,
            StateAfter = afterCount > 0 ? "Explorer actif." : "Explorer non détecté.",
            WasConfirmed = true,
            WasElevated = false
        };

        async Task EnsureExplorerAsync(CancellationToken token)
        {
            after = await PollAsync(session, explorerPath, HasEligibleExplorer, token).ConfigureAwait(false);
            if (HasEligibleExplorer(after))
                return;

            token.ThrowIfCancellationRequested();
            launchAttempted = true;
            try
            {
                var result = await _runner.LaunchAsync(
                    new ProcessLaunchRequest("explorer.exe", Array.Empty<string>(), UseShellExecute: false),
                    token).ConfigureAwait(false);
                if (result.LaunchError is not null)
                    throw new InvalidOperationException(result.LaunchError);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // For this non-waiting request, the runner only checks cancellation before launch.
                launchAttempted = false;
                throw;
            }

            waitingAfterLaunch = true;
            after = await PollAsync(session, explorerPath, HasEligibleExplorer, token).ConfigureAwait(false);
            waitingAfterLaunch = false;
        }
    }

    private async Task<Observation[]> PollAsync(int session, string path,
        Func<Observation[], bool> condition, CancellationToken token)
    {
        var startedAt = Stopwatch.GetTimestamp();
        for (var waited = TimeSpan.Zero; ; waited += PollInterval)
        {
            token.ThrowIfCancellationRequested();
            var current = Observe(session, path);
            var remaining = WaitLimit - Stopwatch.GetElapsedTime(startedAt);
            if (condition(current) || waited >= WaitLimit || remaining <= TimeSpan.Zero)
                return current;
            await _delay(remaining < PollInterval ? remaining : PollInterval, token).ConfigureAwait(false);
        }
    }

    private Observation[] Observe(int session, string path, Action<Observation[]>? act = null)
    {
        var processes = _processProvider("explorer");
        try
        {
            var observations = new List<Observation>();
            foreach (var process in processes)
            {
                (int Pid, string Name) identity;
                try { identity = _processIdentity(process); }
                catch (Exception ex) when (ProcessUnavailable(ex)) { continue; }

                DateTime? startedAt = null;
                try { startedAt = _processStart(process); }
                catch (Exception ex) when (ProcessUnavailable(ex)) { }

                var eligible = false;
                try
                {
                    eligible = string.Equals(identity.Name, "explorer", StringComparison.OrdinalIgnoreCase) &&
                        _processSession(process) == session &&
                        string.Equals(_processPath(process), path, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ProcessUnavailable(ex)) { }
                observations.Add(new(process, identity.Pid, startedAt, eligible));
            }

            var snapshot = observations.ToArray();
            act?.Invoke(snapshot);
            return snapshot;
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    private sealed record Observation(Process Process, int Pid, DateTime? StartedAt, bool Eligible);

    private static bool HasEligibleExplorer(Observation[] current) => current.Any(item => item.Eligible);

    private static bool HasOldExplorer(Observation[] current, Observation[] targets) =>
        current.Any(item => targets.Any(target => target.Pid == item.Pid &&
            (target.StartedAt is null || item.StartedAt is null || target.StartedAt == item.StartedAt)));

    private static bool ProcessUnavailable(Exception error) =>
        error is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException or UnauthorizedAccessException;

    private static int CurrentSession()
    {
        using var current = Process.GetCurrentProcess();
        return current.SessionId;
    }

    private static void StopExplorer(Process process, DateTime? startedAt, int session, string expectedPath)
    {
        using var current = Process.GetProcessById(process.Id);
        // Hold the handle across revalidation and termination, including when a PID is reused.
        _ = current.SafeHandle;
        if (string.Equals(current.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase) &&
            current.SessionId == session &&
            string.Equals(current.MainModule?.FileName, expectedPath, StringComparison.OrdinalIgnoreCase) &&
            (!startedAt.HasValue || current.StartTime == startedAt))
            current.Kill(entireProcessTree: false);
    }

    public static string? DefaultIconCacheDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return local.Length == 0 ? null : Path.Combine(local, "Microsoft", "Windows", "Explorer");
    }

    private int ClearIconCache(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = _cacheDirectory();
        if (directory is null)
            return 0;

        var missed = 0;
        try
        {
            var ancestors = new Stack<string>();
            for (DirectoryInfo? parent = new(directory); parent is not null; parent = parent.Parent)
                ancestors.Push(parent.FullName);
            foreach (var ancestor in ancestors)
                if ((_fileAttributes(ancestor) & FileAttributes.ReparsePoint) != 0)
                    return 0;

            foreach (var file in _cacheEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (!Path.GetFileName(file).StartsWith("iconcache", StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    var attributes = _fileAttributes(file);
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
                        _deleteFile(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { missed++; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return missed;
    }

    public static void DeleteIconCacheFile(string file)
    {
        var attributes = File.GetAttributes(file);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException();

        if ((attributes & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        File.Delete(file);
    }
}
