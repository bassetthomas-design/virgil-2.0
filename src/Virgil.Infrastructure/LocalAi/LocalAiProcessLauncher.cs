using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Virgil.Infrastructure.LocalAi;

public interface ILocalAiProcess : IAsyncDisposable
{
    bool HasExited { get; }
    Task WaitForExitAsync(CancellationToken ct);
    void Kill();
}

public interface ILocalAiProcessLauncher
{
    ILocalAiProcess Start(string executablePath, IReadOnlyList<string> arguments);
}

public sealed class LocalAiProcessLauncher : ILocalAiProcessLauncher
{
    public ILocalAiProcess Start(string executablePath, IReadOnlyList<string> arguments)
    {
        var fullPath = Path.GetFullPath(executablePath);
        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            WorkingDirectory = Path.GetDirectoryName(fullPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Server process failed to start.");
        var owned = new LocalAiProcess(process);
        try
        {
            owned.AssignJob();
            // Drain both streams. The server may print launch arguments or request data.
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return owned;
        }
        catch
        {
            try { owned.Kill(); }
            finally { owned.DisposeResources(); }
            throw;
        }
    }

    private sealed class LocalAiProcess(Process process) : ILocalAiProcess
    {
        private WindowsJobObject? _job;
        public bool HasExited
        {
            get
            {
                try { return process.HasExited; }
                catch (InvalidOperationException) { return true; }
            }
        }

        public void AssignJob()
        {
            if (OperatingSystem.IsWindows())
            {
                _job = new WindowsJobObject();
                _job.Assign(process);
            }
        }

        public Task WaitForExitAsync(CancellationToken ct) => process.WaitForExitAsync(ct);

        public void Kill()
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // Already exited or never started.
        }

        public ValueTask DisposeAsync()
        {
            DisposeResources();
            return ValueTask.CompletedTask;
        }

        public void DisposeResources()
        {
            if (OperatingSystem.IsWindows()) _job?.Dispose();
            process.Dispose();
        }
    }
}

public static class LocalAiPorts
{
    public static int PickEphemeral()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally { listener.Stop(); }
    }
}
