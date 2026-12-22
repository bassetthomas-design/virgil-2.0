using System.Runtime.InteropServices;
using Virgil.Core.LocalAi;

namespace Virgil.Infrastructure.LocalAi;

/// <summary>
/// Reads the local drive and total physical memory for the activation check.
/// </summary>
public sealed class WindowsLocalAiStorageProbe : ILocalAiStorageProbe
{
    public LocalAiStorageFacts Read(string folder)
    {
        var ram = ReadTotalRam();
        var unavailable = new LocalAiStorageFacts(false, null, null, ram);

        try
        {
            var candidate = Path.GetFullPath(folder);
            var root = Path.GetPathRoot(candidate);
            if (string.IsNullOrEmpty(root))
            {
                return unavailable;
            }

            var drive = new DriveInfo(root);
            if (drive.DriveType == DriveType.Network || !drive.IsReady || !Directory.Exists(root))
            {
                return unavailable;
            }

            // The installation creates the selected folder when its parent is reachable.
            var invalidNameCharacters = Path.GetInvalidFileNameChars();
            candidate = Path.TrimEndingDirectorySeparator(candidate);
            while (!Directory.Exists(candidate))
            {
                if (Path.GetFileName(candidate).IndexOfAny(invalidNameCharacters) >= 0 || File.Exists(candidate))
                {
                    return unavailable;
                }

                var parent = Path.GetDirectoryName(candidate);
                if (parent is null)
                {
                    return unavailable;
                }

                candidate = parent;
            }

            return new LocalAiStorageFacts(
                FolderReachable: true,
                FileSystem: drive.DriveFormat,
                FreeBytes: drive.AvailableFreeSpace,
                TotalRamBytes: ram,
                DriveRoot: root.TrimEnd('\\'),
                IsRemovableDrive: drive.DriveType == DriveType.Removable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return unavailable;
        }
    }

    private static ulong? ReadTotalRam()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status) ? status.TotalPhysical : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
