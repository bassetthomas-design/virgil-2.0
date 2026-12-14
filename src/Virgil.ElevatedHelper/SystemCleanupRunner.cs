namespace Virgil.ElevatedHelper;

internal interface ISystemCleanupHost
{
    WindowsUpdateServiceInfo InspectService(string name);
    WindowsUpdateServiceState ReadServiceState(string name);
    void RequestStop(string name);
    void RequestStart(string name);
    FileAttributes? ReadAttributes(string path);
    IReadOnlyList<string> EnumerateEntries(string directory);
    bool IsRebootPending();
    (int Files, long Bytes) DeleteEntry(string path);
}

internal sealed class SystemCleanupRunner(ISystemCleanupHost host, TimeProvider timeProvider, string systemDirectory)
{
    private const string ErrorPrefix = "VIRGIL|cleanup|ERROR|";
    private static readonly string[] Services = ["wuauserv", "bits"];

    public async Task<ElevatedCommandResult> RunAsync(CancellationToken cancellationToken)
    {
        var root = Path.Combine(Path.GetDirectoryName(systemDirectory)!, "SoftwareDistribution", "Download");
        var lines = new List<string>();
        var restartErrors = new List<string>();
        var deletedFiles = 0;
        long deletedBytes = 0;
        var remaining = 0;
        var failedEntries = 0;
        var code = 0;
        var service = "wuauserv";
        var toStop = new List<string>();
        var toRestore = new List<string>();
        try
        {
            var attributes = host.ReadAttributes(root);
            if (attributes is null)
            {
                lines.Add("Dossier Download absent : rien à nettoyer.");
                return Finish(0);
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                Error("Dossier refusé : point de réanalyse détecté.");
                return Finish(1);
            }
            try
            {
                WindowsUpdateResetRunner.RequireIdle("TrustedInstaller", host.ReadServiceState("TrustedInstaller"));
                if (host.IsRebootPending()) throw new InvalidOperationException("redémarrez d’abord le PC");
            }
            catch (Exception ex)
            {
                Error($"Nettoyage du cache Windows Update non lancé : {ex.Message.TrimEnd('.')}. Aucun fichier supprimé.");
                return Finish(3);
            }
            if (cancellationToken.IsCancellationRequested)
            {
                Error("Nettoyage annulé avant l'arrêt des services : aucun fichier supprimé.");
                return Finish(-1);
            }

            try
            {
                foreach (var name in Services)
                {
                    service = name;
                    var initial = host.InspectService(name);
                    if (initial.State == WindowsUpdateServiceState.Stopped) continue;
                    toStop.Add(name);
                    if (!initial.Disabled) toRestore.Add(name);
                }
                foreach (var name in toStop)
                {
                    service = name;
                    host.RequestStop(name);
                    await WaitAsync(name, WindowsUpdateServiceState.Stopped).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                Error($"Arrêt impossible du service {service} : aucun fichier supprimé.");
                code = 1;
            }

            if (code == 0)
            {
                var entries = host.EnumerateEntries(root);
                for (var i = 0; i < entries.Count; i++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        var skipped = entries.Count - i;
                        remaining += skipped;
                        Error($"Nettoyage annulé : {skipped} élément(s) non supprimé(s).");
                        code = -1;
                        break;
                    }
                    var entry = entries[i];
                    var name = Path.GetFileName(entry);
                    try
                    {
                        if (host.ReadAttributes(entry) is { } info && info.HasFlag(FileAttributes.ReparsePoint))
                            EntryError($"Élément ignoré (point de réanalyse) : {name}");
                        else
                        {
                            var (files, bytes) = host.DeleteEntry(entry);
                            deletedFiles += files;
                            deletedBytes += bytes;
                        }
                    }
                    catch (Exception ex)
                    {
                        EntryError($"Suppression impossible : {name} ({ex.Message})");
                    }
                }
                if (failedEntries > 20) Error($"… et {failedEntries - 20} autre(s) élément(s) non supprimé(s).");
                if (code == 0 && remaining > 0) code = 1;
            }
        }
        catch (Exception ex)
        {
            Error($"Nettoyage Windows impossible : {ex.Message}");
            code = 1;
        }
        finally
        {
            foreach (var name in Enumerable.Reverse(toRestore))
            {
                try
                {
                    if (host.ReadServiceState(name) == WindowsUpdateServiceState.Running) continue;
                    host.RequestStart(name);
                    await WaitAsync(name, WindowsUpdateServiceState.Running).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    restartErrors.Add(ErrorPrefix + $"Le service {name} n'a pas redémarré : redémarrez le PC pour que Windows le relance.");
                    code = 2;
                }
            }
        }
        // Les erreurs de relance doivent rester visibles dans les rapports à nombre de lignes limité.
        lines.InsertRange(0, restartErrors);
        return Finish(code);

        void Error(string message) => lines.Add(ErrorPrefix + message.Replace('\r', ' ').Replace('\n', ' '));

        void EntryError(string message)
        {
            remaining++;
            if (++failedEntries <= 20) Error(message);
        }

        ElevatedCommandResult Finish(int exitCode)
        {
            lines.Add($"VIRGIL|cleanup|DONE|{deletedFiles}|{remaining}|{deletedBytes}");
            return new(exitCode, string.Join("\n", lines), "", Cancelled: exitCode == -1);
        }
    }

    private async Task WaitAsync(string name, WindowsUpdateServiceState expected)
    {
        var start = timeProvider.GetTimestamp();
        while (host.ReadServiceState(name) != expected)
        {
            if (timeProvider.GetElapsedTime(start) >= TimeSpan.FromSeconds(30)) throw new TimeoutException();
            await Task.Delay(TimeSpan.FromMilliseconds(250), timeProvider, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
