using System.IO;
using System.IO.Compression;
using Virgil.Core.LocalAi;

namespace Virgil.Infrastructure.LocalAi;

public static class LocalAiZipExtractor
{
    public const int MaxEntries = 200;
    public const long MaxUncompressedBytes = 300L * 1024 * 1024;
    internal const string ServerFileName = "llama-server.exe";

    public static LocalAiDownloadFailure Extract(string archivePath, string targetDirectory, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
            if (Path.GetDirectoryName(target) is null)
                return LocalAiDownloadFailure.FileSystemError;

            var staging = $"{target}.tmp-{Guid.NewGuid():N}";
            var createdStaging = false;
            try
            {
                using (var file = File.OpenRead(archivePath))
                using (var archive = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    if (archive.Entries.Count > MaxEntries)
                        return LocalAiDownloadFailure.UnsafeArchive;

                    var prefix = staging + Path.DirectorySeparatorChar;
                    var files = new List<(ZipArchiveEntry Entry, string Destination)>();
                    long remaining = MaxUncompressedBytes;
                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var name = entry.FullName.Replace('\\', '/');
                        if (entry.Length < 0 || entry.Length > remaining || Path.IsPathRooted(name)
                            || name.TrimEnd('/').Split('/').Any(segment => !IsSafeSegment(segment)))
                            return LocalAiDownloadFailure.UnsafeArchive;

                        remaining -= entry.Length;
                        var destination = Path.GetFullPath(Path.Combine(staging, name));
                        if (!destination.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            return LocalAiDownloadFailure.UnsafeArchive;
                        if (!name.EndsWith('/'))
                            files.Add((entry, destination));
                    }

                    if (!files.Any(item => item.Entry.FullName == ServerFileName))
                        return LocalAiDownloadFailure.UnsafeArchive;

                    ct.ThrowIfCancellationRequested();
                    Directory.CreateDirectory(staging);
                    createdStaging = true;
                    var buffer = new byte[81920];
                    foreach (var (entry, destination) in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        using var input = entry.Open();
                        using var output = new FileStream(destination, FileMode.CreateNew);
                        // Enforce the declared length even when the decompressor reports extra data.
                        var unread = entry.Length;
                        for (var read = input.Read(buffer); read > 0; read = input.Read(buffer))
                        {
                            ct.ThrowIfCancellationRequested();
                            if (read > unread)
                                return LocalAiDownloadFailure.UnsafeArchive;
                            output.Write(buffer, 0, read);
                            unread -= read;
                        }

                        if (unread != 0)
                            return LocalAiDownloadFailure.UnsafeArchive;
                    }
                }

                ct.ThrowIfCancellationRequested();
                if (Directory.Exists(target))
                    Directory.Delete(target, recursive: true);
                Directory.Move(staging, target);
                createdStaging = false;
                return LocalAiDownloadFailure.None;
            }
            finally
            {
                if (createdStaging)
                    Directory.Delete(staging, recursive: true);
            }
        }
        catch (OperationCanceledException) { return LocalAiDownloadFailure.Cancelled; }
        catch (InvalidDataException) { return LocalAiDownloadFailure.UnsafeArchive; }
        catch (IOException) { return LocalAiDownloadFailure.FileSystemError; }
        catch (UnauthorizedAccessException) { return LocalAiDownloadFailure.FileSystemError; }
    }

    internal static bool IsSafeSegment(string segment)
    {
        if (segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ')
            || segment.Any(character => character < ' ' || "<>:\"/\\|?*".Contains(character)))
            return false;

        // Windows treats device names as special even when they have an extension.
        var stem = segment.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            && !(stem.Length == 4 && "123456789¹²³".Contains(stem[3])
                && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)));
    }
}
