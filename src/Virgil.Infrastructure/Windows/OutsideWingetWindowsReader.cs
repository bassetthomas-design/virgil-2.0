using System.Text.Json;
using Virgil.Core.Processes;
using Virgil.Core.Updates;

namespace Virgil.Infrastructure.Windows;

public interface IOutsideWingetRegistryAccess
{
    IReadOnlyList<OutsideWingetInstalledEntry> ReadUninstallEntries();
}

public sealed record OutsideWingetInstalledEntry(string Name, string Version, bool SystemComponent);

public sealed class OutsideWingetWindowsReader(IProcessRunner runner, IOutsideWingetRegistryAccess? registry = null) : IOutsideWingetReader
{
    public async Task<OutsideWingetSnapshot> ReadAsync(CancellationToken token)
    {
        var script = registry is null ? Script : ScriptPreamble + "\n" + ManagedScript;
        var snapshot = await ReadSnapshotAsync(script, token).ConfigureAwait(false);
        if (registry is null) return snapshot;

        token.ThrowIfCancellationRequested();
        try
        {
            var installed = registry.ReadUninstallEntries().Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
                .Select(entry => new OutsideWingetApplication(entry.Name, entry.Version, entry.SystemComponent)).ToArray();
            return snapshot with { Installed = installed };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return snapshot with { IsComplete = false };
        }
    }

    private async Task<OutsideWingetSnapshot> ReadSnapshotAsync(string script, CancellationToken token)
    {
        var result = await runner.RunAsync(new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script], TimeSpan.FromSeconds(45)), token).ConfigureAwait(false);
        if (result.ExitCode != 0 || result.TimedOut || result.Cancelled || result.LaunchError is not null)
            return new([], [], false);
        try { return JsonSerializer.Deserialize<OutsideWingetSnapshot>(result.StandardOutput, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new([], [], false); }
        catch (JsonException) { return new([], [], false); }
    }

    private const string Script = ScriptPreamble + "\n" + RegistryScript + "\n" + ManagedScript;

    private const string ScriptPreamble = """
        $ErrorActionPreference='Stop'; [Console]::OutputEncoding=[System.Text.Encoding]::UTF8
        $installed=@(); $managed=@(); $complete=$true
        """;

    // Clés ouvertes avec writable=false, quatre combinaisons ruche/vue ; aucun désinstalleur n'est lu ou lancé.
    private const string RegistryScript = """
        foreach($hive in @([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryHive]::CurrentUser)) {
          foreach($view in @([Microsoft.Win32.RegistryView]::Registry32,[Microsoft.Win32.RegistryView]::Registry64)) {
            $root=$null; $key=$null
            try {
              $root=[Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,$view)
              $key=$root.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',$false)
              if($null -eq $key){continue}
              foreach($name in $key.GetSubKeyNames()) {
                $entry=$null
                try {
                  $entry=$key.OpenSubKey($name,$false)
                  $display=[string]$entry.GetValue('DisplayName','')
                  if([string]::IsNullOrWhiteSpace($display)){continue}
                  $system=($entry.GetValue('SystemComponent',0) -eq 1) -or ($null -ne $entry.GetValue('ParentKeyName')) -or ($null -ne $entry.GetValue('ReleaseType'))
                  $installed+=@{Name=$display;Version=[string]$entry.GetValue('DisplayVersion','');SystemComponent=$system}
                } catch {$complete=$false} finally {if($null -ne $entry){$entry.Dispose()}}
              }
            } catch {$complete=$false} finally {if($null -ne $key){$key.Dispose()};if($null -ne $root){$root.Dispose()}}
          }
        }
        """;

    private const string ManagedScript = """
        try {
          $packages=@(Get-AppxPackage -ErrorAction Stop)
          foreach($package in $packages) {
            $managed+=[string]$package.Name
            try {
              $manifest=Get-AppxPackageManifest -Package $package.PackageFullName -ErrorAction Stop
              $display=[string]$manifest.Package.Properties.DisplayName
              if($display -and -not $display.StartsWith('ms-resource:')){$managed+=$display}
            } catch {$complete=$false}
          }
          if(Get-Module -ListAvailable -Name Microsoft.WinGet.Client) {
            Import-Module Microsoft.WinGet.Client -ErrorAction Stop
            $managed+=@(Get-WinGetPackage -ErrorAction Stop | Where-Object { $_.Source -in "winget","msstore" } | ForEach-Object {$_.Name})
          } else {
            $command=Get-Command winget.exe -ErrorAction Stop
            $lines=@(& $command.Source list --accept-source-agreements --disable-interactivity 2>&1)
            if($LASTEXITCODE -ne 0 -or ($lines -match 'Failed|échec|0x8A15|0x80070005')){throw 'Inventaire indisponible'}
            $separator=-1
            for($i=0;$i -lt $lines.Count;$i++){if([string]$lines[$i] -match '^\s*-{5,}\s*$'){$separator=$i;break}}
            if($separator -lt 1){throw 'Inventaire incomplet'}
            $gap=[regex]::Match([string]$lines[$separator-1],'\S\s{2,}')
            if(-not $gap.Success){throw 'Colonnes indisponibles'}
            $width=$gap.Index+$gap.Length
            foreach($line in $lines[($separator+1)..($lines.Count-1)]) {
              if([string]$line -and $line.Length -ge $width) {
                if($line -notmatch '\s(winget|msstore)\s*$'){continue}
                    $name=$line.Substring(0,$width).Trim()
                if($name.Contains('…') -or $name.EndsWith('...')){$complete=$false} else {$managed+=$name}
              }
            }
          }
        } catch {$complete=$false}
        @{Installed=@($installed);ManagedNames=@($managed);IsComplete=$complete} | ConvertTo-Json -Depth 5 -Compress
        """;
}
