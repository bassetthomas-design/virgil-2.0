using System.Text.Json;
using Virgil.Core.Processes;
using Virgil.Core.Startup;

namespace Virgil.Infrastructure.Windows.Startup;

public interface IPackagedStartupReader
{
    Task<StartupInventory> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Lit les tâches de démarrage déclarées par les paquets du compte actuel.</summary>
public sealed class WindowsPackagedStartupReader(IProcessRunner processRunner) : IPackagedStartupReader
{
    private const string ReadWarning = "Applis du Microsoft Store au démarrage : lecture impossible.";
    private const string PartialWarning = "Applis du Microsoft Store au démarrage : lecture incomplète.";

    // Le script est fixe. Les noms et les chemins des paquets restent des données.
    private const string Script = """
        [Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
        $ErrorActionPreference='Stop'
        Add-Type -TypeDefinition @'
        using System;
        using System.Text;
        using System.Runtime.InteropServices;
        public static class VirgilStartupResource {
          [DllImport("shlwapi.dll", CharSet=CharSet.Unicode)]
          static extern int SHLoadIndirectString(string source, StringBuilder output, uint length, IntPtr reserved);
          public static string Resolve(string value, string fullName, string name) {
            if (String.IsNullOrWhiteSpace(value) || !value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value;
            string resource=value.Substring(12);
            string[] candidates={ value, "ms-resource://"+name+"/resources/"+resource.TrimStart('/'), "ms-resource://"+name+"/"+resource.TrimStart('/') };
            foreach(var candidate in candidates) {
              var result=new StringBuilder(4096);
              if(SHLoadIndirectString("@{"+fullName+"?"+candidate+"}",result,4096,IntPtr.Zero)==0 && result.Length>0) return result.ToString();
            }
            return null;
          }
        }
        '@

        $errors=0
        $rows=@(foreach($p in Get-AppxPackage) {
          if($p.IsResourcePackage){continue}
          try {
            $manifest=Get-AppxPackageManifest -Package $p.PackageFullName
            $properties=$manifest.Package.Properties
            $name=[VirgilStartupResource]::Resolve([string]$properties.DisplayName,$p.PackageFullName,$p.Name)
            $publisher=[VirgilStartupResource]::Resolve([string]$properties.PublisherDisplayName,$p.PackageFullName,$p.Name)
            $extensions=$manifest.SelectNodes("//*[local-name()='Extension' and @Category='windows.startupTask']")
            foreach($extension in $extensions) {
              $executable=$extension.GetAttribute('Executable')
              if(!$executable){
                $application=$extension.SelectSingleNode("ancestor::*[local-name()='Application'][1]")
                if($application){$executable=$application.GetAttribute('Executable')}
              }
              $path=if($executable -and $p.InstallLocation){Join-Path $p.InstallLocation $executable}
              foreach($task in $extension.SelectNodes("*[local-name()='StartupTask']")) {
                $taskId=$task.GetAttribute('TaskId')
                if(!$taskId){continue}
                $displayName=$name
                if(!$displayName){
                  $displayName=[VirgilStartupResource]::Resolve($task.GetAttribute('DisplayName'),$p.PackageFullName,$p.Name)
                }
                if(!$displayName){$displayName=$p.Name}
                $enabled=$null
                $manifestEnabled=$false
                if([bool]::TryParse($task.GetAttribute('Enabled'),[ref]$manifestEnabled)){$enabled=$manifestEnabled}
                $state=$null
                $key="HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\$($p.PackageFamilyName)\$taskId"
                if(Test-Path -LiteralPath $key){
                  $candidate=(Get-Item -LiteralPath $key).GetValue('State')
                  if($candidate -is [int]){$state=$candidate}
                }
                [pscustomobject]@{Name=$displayName; Publisher=$publisher; TaskId=$taskId; Enabled=$enabled; Path=$path; State=$state}
              }
            }
          } catch { $errors++ }
        })
        $items=[pscustomobject]@{Items=$rows; Errors=$errors}
        ConvertTo-Json -InputObject $items -Depth 3 -Compress
        """;

    public async Task<StartupInventory> ReadAsync(CancellationToken cancellationToken)
    {
        var result = await processRunner.RunAsync(new("powershell.exe",
            ["-NoProfile", "-NonInteractive", "-Command", Script], TimeSpan.FromSeconds(30)), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.Cancelled || result.TimedOut || result.ExitCode != 0 || result.LaunchError is not null)
            return new([], [ReadWarning]);
        return Parse(result.StandardOutput);
    }

    public static StartupInventory Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json.Trim().TrimStart('\uFEFF'));
            var root = document.RootElement;
            var rows = root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("Items");
            var items = new List<StartupItem>();
            foreach (var row in rows.EnumerateArray())
            {
                var name = Text(row, "Name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var publisher = Text(row, "Publisher");
                int? state = row.TryGetProperty("State", out var stateValue) && stateValue.ValueKind == JsonValueKind.Number &&
                    stateValue.TryGetInt32(out var number) ? number : null;
                bool? enabled = row.TryGetProperty("Enabled", out var enabledValue) ? enabledValue.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null
                } : null;
                items.Add(new(name, "Compte actuel · Appli Microsoft Store", Text(row, "Path"), State(state, enabled),
                    string.IsNullOrWhiteSpace(publisher) ? "Éditeur inconnu" : publisher, "Non vérifiée",
                    "Impact au démarrage non mesuré"));
            }

            var partial = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Errors", out var errors) &&
                errors.ValueKind == JsonValueKind.Number && errors.TryGetInt32(out var count) && count > 0;
            return new(items, partial ? [PartialWarning] : []);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return new([], [ReadWarning]);
        }
    }

    private static string Text(JsonElement row, string property) =>
        row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    public static string State(int? state, bool? manifestEnabled) => state switch
    {
        2 => "Activé",
        4 => "Activé (stratégie)",
        0 or 1 => "Désactivé",
        3 => "Désactivé (stratégie)",
        null when manifestEnabled == true => "Activé",
        null when manifestEnabled == false => "Désactivé",
        _ => "État inconnu"
    };
}
