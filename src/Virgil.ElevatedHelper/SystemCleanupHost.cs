namespace Virgil.ElevatedHelper;

internal sealed class SystemCleanupHost : ISystemCleanupHost
{
    private readonly WindowsUpdateResetHost _host = new();

    public WindowsUpdateServiceInfo InspectService(string name) => _host.InspectService(name);
    public WindowsUpdateServiceState ReadServiceState(string name) => _host.ReadServiceState(name);
    public void RequestStop(string name) => _host.RequestStop(name);
    public void RequestStart(string name) => _host.RequestStart(name);
    public FileAttributes? ReadAttributes(string path) => _host.ReadAttributes(path);
    public IReadOnlyList<string> EnumerateEntries(string directory) => Directory.GetFileSystemEntries(directory);

    public void DeleteEntry(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Point de réanalyse détecté.");
        if (attributes.HasFlag(FileAttributes.Directory))
            Directory.Delete(path, recursive: true);
        else
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}
