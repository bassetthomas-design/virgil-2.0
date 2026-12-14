namespace Virgil.ElevatedHelper;

internal sealed class SystemCleanupHost : ISystemCleanupHost
{
    private readonly WindowsUpdateResetHost _host = new();

    public WindowsUpdateServiceInfo InspectService(string name) => _host.InspectService(name);
    public WindowsUpdateServiceState ReadServiceState(string name) => _host.ReadServiceState(name);
    public void RequestStop(string name) => _host.RequestStop(name);
    public void RequestStart(string name) => _host.RequestStart(name);
    public FileAttributes? ReadAttributes(string path) => _host.ReadAttributes(path);
    public IReadOnlyList<string> EnumerateEntries(string directory)
    {
        EnsureOrdinaryDirectory(directory);
        return Directory.GetFileSystemEntries(directory);
    }

    public bool IsRebootPending() => _host.IsRebootPending();

    public (int Files, long Bytes) DeleteEntry(string path)
    {
        EnsureOrdinaryDirectory(Path.GetDirectoryName(path)!);
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Point de réanalyse détecté.");
        if (attributes.HasFlag(FileAttributes.Directory))
        {
            var files = 0;
            long bytes = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true
            };
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
            {
                files++;
                bytes += file.Length;
            }
            Directory.Delete(path, recursive: true);
            return (files, bytes);
        }
        else
        {
            var length = new FileInfo(path).Length;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return (1, length);
        }
    }

    private static void EnsureOrdinaryDirectory(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            var attributes = File.GetAttributes(current);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("Dossier refusé : point de réanalyse détecté.");
        }
    }
}
