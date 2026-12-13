using System.Text.Json;
using Virgil.Core.Processes;
using Virgil.Core.Updates;

namespace Virgil.Infrastructure.Windows;

public sealed class StoreWindowsClient(IProcessRunner runner) : IStoreUpdateClient
{
    public async Task<StoreSearch> SearchAsync(CancellationToken token)
    {
        var versions = await ReadVersionsAsync(token).ConfigureAwait(false);
        var inventory = versions.Count == 0 ? "Inventaire MSIX indisponible." : $"{versions.Count} familles MSIX locales (compte actif).";
        return new(false, inventory + " " + Manual, []);
    }
    public async Task<IReadOnlyDictionary<string, string>> ReadVersionsAsync(CancellationToken token)
    {
        var result = await RunAsync("$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $versions=@{}; Get-AppxPackage -ErrorAction Stop | ForEach-Object {$versions[$_.PackageFamilyName]=$_.Version.ToString()}; ConvertTo-Json -InputObject $versions -Compress", TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
        if (!Succeeded(result)) throw new InvalidOperationException("Lecture de version indisponible.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(result.StandardOutput) ?? throw new InvalidOperationException("Version absente.");
    }
    private const string Manual = "Bibliothèque et dépendances non vérifiables ici : ouvrez Microsoft Store → Téléchargements. Seuls les ID msstore vérifiés passent par WinGet.";
    public Task<StoreStart> StartAsync(StorePackage package, CancellationToken token) =>
        Task.FromResult(new StoreStart(false, Manual) { WasUnsupported = true });

    private Task<ProcessRunResult> RunAsync(string script, TimeSpan timeout, CancellationToken token) =>
        runner.RunAsync(new("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", script], timeout), token);
    private static bool Succeeded(ProcessRunResult result) => result.ExitCode == 0 && !result.TimedOut && !result.Cancelled && result.LaunchError is null;
}
