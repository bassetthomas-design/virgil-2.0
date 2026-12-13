using Microsoft.Win32;
using Virgil.Core.Processes;
using Virgil.Core.Updates;

namespace Virgil.Infrastructure.Windows;

public sealed class SteamWindowsClient : ISteamClient
{
    private readonly IProcessRunner _runner;
    private readonly ISteamReadAccess _access;
    private readonly ILauncherShutdownBackend _processes;
    private readonly SteamExecutableGuard _guard;
    private readonly SteamProcessLauncher _launcher;
    public SteamWindowsClient(IProcessRunner runner, ISteamReadAccess? access = null,
        ILauncherShutdownBackend? processes = null, Func<string, bool>? verifySignature = null)
    {
        _runner = runner;
        _access = access ?? new SteamWindowsReadAccess();
        _processes = processes ?? new WindowsLauncherShutdownBackend(runner);
        _guard = new(_access.FileExists, verifySignature ?? SteamAuthenticode.IsValveSigned);
        _launcher = new(runner, _guard);
    }
    public async Task<SteamSession> ReadSessionAsync(CancellationToken token)
    {
        var path = _access.ReadExecutablePath();
        var processes = await _processes.ReadAsync("Steam", token).ConfigureAwait(false);
        var running = processes.Processes.Any(p =>
            string.Equals(p.Name ?? Path.GetFileName(p.ExecutablePath), "steam.exe", StringComparison.OrdinalIgnoreCase));
        return new(running && _access.ReadHasActiveUser(), path) { IsProcessRunning = running };
    }
    public Task<IReadOnlyList<SteamGameState>> ReadGamesAsync(CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        return new SteamInventoryReader(_access).Read();
    }, token);
    public Task<SteamExecutableCheck> CheckExecutableAsync(string? path, CancellationToken token)
    { token.ThrowIfCancellationRequested(); return Task.FromResult(_guard.Check(path)); }
    public async Task<bool> OpenDownloadsAsync(CancellationToken token)
    {
        var path = _access.ReadExecutablePath();
        if (path == null || !_guard.Check(path).IsValid) return false;
        token.ThrowIfCancellationRequested();
        var result = await _runner.LaunchAsync(new(path, ["steam://open/downloads"], UseShellExecute: false), token).ConfigureAwait(false);
        return result.Started && result.LaunchError == null;
    }
    public Task<bool> LaunchSilentAsync(string path, CancellationToken token) => _launcher.LaunchAsync(path, token);
}

public sealed class SteamWindowsReadAccess : ISteamReadAccess
{
    public bool ReadHasActiveUser()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess", false);
        // Seul le booléen est transmis au métier ; aucune identité n’est conservée.
        return key?.GetValue("ActiveUser") is int value && value != 0;
    }
    public string? ReadExecutablePath()
    {
        var candidates = new List<string?>();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var valve = root.OpenSubKey(@"Software\Valve\Steam");
                candidates.Add(valve?.GetValue("SteamExe") as string);
                foreach (var name in new[] { "InstallPath", "SteamPath" })
                    if (valve?.GetValue(name) is string directory) candidates.Add(Path.Combine(directory, "steam.exe"));
                using var paths = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\steam.exe");
                candidates.Add(paths?.GetValue(null) as string);
                using var uri = root.OpenSubKey(@"Software\Classes\steam");
                using var command = uri?.OpenSubKey(@"shell\open\command");
                if (uri?.GetValue("URL Protocol") != null) candidates.Add(UriExecutable(command?.GetValue(null) as string));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
            candidates.Add(Path.Combine(Environment.GetFolderPath(folder), "Steam", "steam.exe"));
        return Resolve(candidates, new(FileExists, SteamAuthenticode.IsValveSigned));
    }

    public static string? UriExecutable(string? command)
    {
        if (command == null) return null;
        var match = System.Text.RegularExpressions.Regex.Match(command, "^\"([^\"]+)\" (?:-- )?\"%1\"$");
        return match.Success ? match.Groups[1].Value : null;
    }

    public static string? Resolve(IEnumerable<string?> paths, SteamExecutableGuard guard) =>
        paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Replace('/', '\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(p => p.Length > 3 && char.IsAsciiLetter(p[0])
                && p[1..3] == @":\" && !p[2..].Contains(':') && !p.Contains("..") && guard.Check(p).IsValid);

    public bool FileExists(string path) => File.Exists(path);
    public string ReadText(string path) => File.ReadAllText(path);
    public IReadOnlyList<string> EnumerateManifests(string directory) =>
        Directory.GetFiles(directory, "appmanifest_*.acf", SearchOption.TopDirectoryOnly);
}
