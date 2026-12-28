using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Virgil.Infrastructure.Processes;

public static class InstallerProcessLifetime
{
    internal static Task Track(Process launcher, string installerPath) => Task.Run(async () =>
    {
        using (launcher)
        {
            await WaitForCompletionAsync(installerPath, ReadState(() => (uint)launcher.Id),
                () => launcher.HasExited, Snapshot, InCurrentSession,
                () => Task.Delay(TimeSpan.FromMilliseconds(250))).ConfigureAwait(false);
        }
    });

    public readonly record struct Entry(uint Id, uint ParentId, string Image);

    public static async Task WaitForCompletionAsync(string installerPath, uint? launcherId,
        Func<bool> launcherHasExited, Func<IEnumerable<Entry>> snapshot, Func<uint, bool> inCurrentSession, Func<Task> delay)
    {
        var launcher = Path.GetFileName(installerPath);
        var child = Path.ChangeExtension(launcher, ".tmp");
        while (true)
        {
            // Check the handle before taking a snapshot to see any child spawned just before exit.
            var exited = ReadState(launcherHasExited);
            if (exited != false && ReadState(() => snapshot().Any(entry => IsSetup(entry, exited))) == false)
                return;

            await delay().ConfigureAwait(false);
        }

        bool IsSetup(Entry entry, bool? exited)
        {
            if (entry.Id == launcherId) return exited is null;
            var isChild = ImageMatches(entry, child);
            if (isChild && entry.ParentId == launcherId) return true;
            // Elevation can respawn the launcher under a different parent.
            return (isChild || ImageMatches(entry, launcher)) && ReadState(() => inCurrentSession(entry.Id)) != false;
        }
    }

    private static bool ImageMatches(Entry entry, string image) =>
        string.Equals(entry.Image, image, StringComparison.OrdinalIgnoreCase);

    private static bool InCurrentSession(uint id)
    {
        using var candidate = Process.GetProcessById((int)id);
        using var current = Process.GetCurrentProcess();
        return candidate.SessionId == current.SessionId;
    }

    private static T? ReadState<T>(Func<T> read) where T : struct
    {
        try { return read(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
            or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static IEnumerable<Entry> Snapshot()
    {
        const uint snapshotsOfProcesses = 0x00000002;
        const int noMoreFiles = 18;
        // The system snapshot includes elevated images and parent IDs without opening them.
        using var snapshot = CreateToolhelp32Snapshot(snapshotsOfProcesses, 0);
        if (snapshot.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        var entry = new NativeEntry { Size = (uint)Marshal.SizeOf<NativeEntry>() };
        for (var found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
            yield return new Entry(entry.Id, entry.ParentId, entry.Image);

        var error = Marshal.GetLastWin32Error();
        if (error != noMoreFiles)
            throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeEntry
    {
        public uint Size, Usage, Id;
        public nuint DefaultHeap;
        public uint ModuleId, Threads, ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Image;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref NativeEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref NativeEntry entry);
}
