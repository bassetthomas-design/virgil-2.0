using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Virgil.ElevatedHelper;

public interface IElevatedCommandRunner
{
    Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec command);
    Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec command, IProgress<int?>? progress,
        CancellationToken cancellationToken) => RunAsync(command);
}

public sealed class ElevatedCommandRunner : IElevatedCommandRunner
{
    public static TimeSpan TimeoutFor(string executable) => executable.ToLowerInvariant() switch
    {
        "sfc.exe" => TimeSpan.FromMinutes(45),
        "cleanmgr.exe" => TimeSpan.FromMinutes(60),
        "dism.exe" => TimeSpan.FromMinutes(60),
        _ => TimeSpan.FromMinutes(5)
    };

    public Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec command) => RunAsync(command, null, CancellationToken.None);

    public async Task<ElevatedCommandResult> RunAsync(ElevatedCommandSpec command, IProgress<int?>? progress,
        CancellationToken cancellationToken)
    {
        if (command.FileName == "virgil-update-reset")
            return await new WindowsUpdateResetRunner(new WindowsUpdateResetHost(), TimeProvider.System,
                Environment.SystemDirectory).RunAsync().ConfigureAwait(false);

        if (command.FileName == "virgil-wu-download-cleanup")
            return await new SystemCleanupRunner(new SystemCleanupHost(), TimeProvider.System,
                Environment.SystemDirectory).RunAsync(cancellationToken).ConfigureAwait(false);

        var script = command.FileName switch
        {
            "virgil-update" => "$ErrorActionPreference='Stop'; Restart-Service -Name wuauserv -ErrorAction Stop; Get-Service wuauserv",
            "virgil-audio" => "$ErrorActionPreference='Stop'; Restart-Service -Name Audiosrv -ErrorAction Stop; Get-Service Audiosrv,AudioEndpointBuilder",
            "virgil-print" => RepairScripts.PrintQueue,
            "virgil-services" => RepairScripts.Services,
            "virgil-restore-point" => RepairScripts.RestorePoint,
            _ => null
        };
        var executablePath = script is null && command.FileName != "powershell.exe"
            ? Path.Combine(Environment.SystemDirectory, command.FileName)
            : Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(executablePath))
            return new ElevatedCommandResult(-1, string.Empty, $"{command.FileName} indisponible.");

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = command.FileName == "sfc.exe" ? Encoding.Unicode
            : Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardOutputEncoding = encoding, StandardErrorEncoding = encoding
        };
        if (script is not null)
        {
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add(script);
        }
        else foreach (var argument in command.Arguments) startInfo.ArgumentList.Add(argument);

        using var timeout = new CancellationTokenSource(TimeoutFor(command.FileName));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var process = new Process { StartInfo = startInfo };
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            if (!process.Start()) return new ElevatedCommandResult(-1, "", "Processus non démarré.");
            var output = ReadAsync(process.StandardOutput, progress);
            var error = ReadAsync(process.StandardError, null);
            if (command.FileName.Equals("wsreset.exe", StringComparison.OrdinalIgnoreCase))
            {
                return await WaitForWsResetAsync(process.WaitForExitAsync, () =>
                {
                    if (!process.HasExited) process.Kill();
                }, output, error, () => process.ExitCode, timeout.Token).ConfigureAwait(false);
            }

            // Une commande système non interruptible conserve son processus, même après demande d’arrêt.
            try { await process.WaitForExitAsync(command.NonInterruptible ? CancellationToken.None : linked.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                await Task.WhenAll(output, error).ConfigureAwait(false);
                return new ElevatedCommandResult(-1, await output.ConfigureAwait(false),
                    cancellationToken.IsCancellationRequested ? "Annulation demandée : commande arrêtée." : "Délai maximal de la commande dépassé.",
                    Cancelled: cancellationToken.IsCancellationRequested, TimedOut: !cancellationToken.IsCancellationRequested);
            }
            var text = await output.ConfigureAwait(false);
            if (command.FileName == "virgil-services") text += "\n" + DefaultAudioEndpoint.Check();
            return new ElevatedCommandResult(process.ExitCode, text, await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException) { return new ElevatedCommandResult(-1, "", "Commande annulée avant démarrage.", Cancelled: true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        { return new ElevatedCommandResult(-1, "", ex.Message); }
    }

    internal static async Task<ElevatedCommandResult> WaitForWsResetAsync(
        Func<CancellationToken, Task> waitForExit,
        Action stopProcess,
        Task<string> output,
        Task<string> error,
        Func<int> exitCode,
        CancellationToken timeout)
    {
        try
        {
            await waitForExit(timeout).ConfigureAwait(false);
            await Task.WhenAll(output, error).WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            stopProcess();
            await waitForExit(CancellationToken.None).ConfigureAwait(false);
            return new ElevatedCommandResult(-1, output.IsCompletedSuccessfully ? await output.ConfigureAwait(false) : "",
                "wsreset n'a pas terminé en 5 minutes.", TimedOut: true);
        }

        return new ElevatedCommandResult(exitCode(), await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    private static async Task<string> ReadAsync(StreamReader reader, IProgress<int?>? progress)
    {
        var output = new StringBuilder();
        var line = new StringBuilder();
        var buffer = new char[256];
        int count;
        var lastPercent = -1;
        while ((count = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
        {
            foreach (var character in buffer.AsSpan(0, count).ToArray())
            {
                if (output.Length < 65536) output.Append(character);
                if (character is '\r' or '\n')
                {
                    var text = line.ToString();
                    var match = Regex.Match(text, @"Total\s*:\s*(\d{1,3}(?:[.,]\d+)?)\s*%");
                    if (!match.Success)
                    {
                        var percentages = Regex.Matches(text, @"(\d{1,3}(?:[.,]\d+)?)\s*%");
                        if (percentages.Count == 1) match = percentages[0];
                    }
                    if (match.Success && double.TryParse(match.Groups[1].Value.Replace(',', '.'),
                        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent))
                    {
                        var value = Math.Clamp((int)percent, 0, 100);
                        if (value > lastPercent)
                        {
                            lastPercent = value;
                            progress?.Report(value);
                        }
                    }
                    line.Clear();
                }
                else if (line.Length < 2048) line.Append(character);
            }
        }
        return output.ToString();
    }
}

public sealed record ElevatedCommandResult(int ExitCode, string StandardOutput, string StandardError,
    bool Cancelled = false, bool TimedOut = false);
