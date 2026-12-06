using System.Text.Json;
using Virgil.Core.Processes;
using Virgil.Core.Startup;

namespace Virgil.Infrastructure.Windows.Startup;

public interface IScheduledTaskReader
{
    Task<StartupInventory> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Lit les tâches à l’ouverture de session via le service de planification.</summary>
public sealed class WindowsScheduledTaskReader(IProcessRunner runner) : IScheduledTaskReader
{
    internal const string Source = "Tâche à l’ouverture de session";
    internal const string ReadWarning = "Inventaire des tâches planifiées incomplet : accès limité.";
    private const string UnavailableCommand = "Commande indisponible";
    private const string ActionExecutable = "$action.Execute";
    private const string Script = $$"""
        [Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
        $ErrorActionPreference='Stop'
        $rows=@(Get-ScheduledTask | Where-Object { $_.Triggers | Where-Object { $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' } } | ForEach-Object {
          $command=$null
          $action=@($_.Actions)[0]
          if ($null -ne $action -and {{ActionExecutable}}) {
            $command=[string]{{ActionExecutable}}
            if ($action.Arguments) { $command='"' + $command.Trim('"') + '" ' + $action.Arguments }
          }
          [pscustomobject]@{Name=[string]$_.TaskName;Path=[string]$_.TaskPath;State=[string]$_.State;Command=$command}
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

            var items = rows.Select(row =>
            {
                var state = row.State switch
                {
                    "Ready" or "Running" or "Queued" => "Activé",
                    "Disabled" => "Désactivé",
                    _ => "État inconnu"
                };
                var command = string.IsNullOrWhiteSpace(row.Command) ? UnavailableCommand : row.Command;
                var metadata = StartupFileMetadata.Read(command, directFile: !command.StartsWith('"'));
                return new StartupItem(row.Name, Source, metadata.Path, state, metadata.Publisher, metadata.Signature,
                    "Impact au démarrage non mesuré");
            }).ToArray();
            return new(items, []);
        }
        catch (JsonException)
        {
            return new([], [ReadWarning]);
        }
    }

    private sealed record ScheduledTask(string Name, string? Path, string? State, string? Command);
}
