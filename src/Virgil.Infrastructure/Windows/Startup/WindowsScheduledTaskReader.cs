using System.Text.Json;
using Virgil.Core.Processes;
using Virgil.Core.Startup;

namespace Virgil.Infrastructure.Windows.Startup;

public interface IScheduledTaskReader
{
    Task<StartupInventory> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Lit les tâches à l’ouverture de session et au démarrage de Windows.</summary>
public sealed class WindowsScheduledTaskReader(IProcessRunner runner) : IScheduledTaskReader
{
    internal const string Source = "Tâche à l’ouverture de session";
    internal const string BootSource = "Tâche au démarrage de Windows";
    private const string UnsupportedTriggerWarning = "Une tâche planifiée a un déclencheur non pris en charge.";
    internal const string ReadWarning = "Inventaire des tâches planifiées incomplet : accès limité.";
    private const string UnavailableCommand = "Commande indisponible";
    private const string ActionExecutable = "$action.Execute";
    private const string Script = $$"""
        [Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
        $ErrorActionPreference='Stop'
        $logon='MSFT_TaskLogonTrigger'
        $boot='MSFT_TaskBootTrigger'
        $rows=@(Get-ScheduledTask | Where-Object {
          $_.Triggers | Where-Object { $_.CimClass.CimClassName -in @($logon,$boot) }
        } | ForEach-Object {
          $trigger='Boot'
          if ($_.Triggers | Where-Object { $_.CimClass.CimClassName -eq $logon }) { $trigger='Logon' }
          $command=$null
          $action=@($_.Actions)[0]
          if ($null -ne $action -and {{ActionExecutable}}) {
            $command=[string]{{ActionExecutable}}
            if ($action.Arguments) { $command='"' + $command.Trim('"') + '" ' + $action.Arguments }
          }
          [pscustomobject]@{Name=[string]$_.TaskName;Path=[string]$_.TaskPath;State=[string]$_.State;Command=$command;Trigger=$trigger}
        })
        ConvertTo-Json -InputObject $rows -Compress
        """;

    public async Task<StartupInventory> ReadAsync(CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", Script],
            TimeSpan.FromSeconds(30)), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result is not { ExitCode: 0, TimedOut: false, Cancelled: false, LaunchError: null })
            return new([], [ReadWarning]);

        try
        {
            var rows = JsonSerializer.Deserialize<ScheduledTask[]>(result.StandardOutput);
            if (rows is null || rows.Any(row => row is null || string.IsNullOrWhiteSpace(row.Name)))
                return new([], [ReadWarning]);

            var supported = rows.Where(row => row.Trigger is null or "Logon" or "Boot").ToArray();
            var items = supported.Select(row =>
            {
                var state = row.State switch
                {
                    "Ready" or "Running" or "Queued" => "Activé",
                    "Disabled" => "Désactivé",
                    _ => "État inconnu"
                };
                var command = string.IsNullOrWhiteSpace(row.Command) ? UnavailableCommand : row.Command;
                var metadata = StartupFileMetadata.Read(command, directFile: !command.StartsWith('"'));
                var source = row.Trigger == "Boot" ? BootSource : Source;
                return new StartupItem(row.Name, source, metadata.Path, state, metadata.Publisher, metadata.Signature,
                    "Impact au démarrage non mesuré", TaskFolder: row.Path);
            }).ToArray();
            return new(items, supported.Length == rows.Length ? [] : [UnsupportedTriggerWarning]);
        }
        catch (JsonException)
        {
            return new([], [ReadWarning]);
        }
    }

    private sealed record ScheduledTask(string Name, string? Path, string? State, string? Command, string? Trigger);
}
