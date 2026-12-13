using System.IO.Compression;
using IOTC_Share.Security;

namespace IOTC_Share.Services;

public static class CompressionService
{
    // Creates a ZIP archive. CompressionLevel.NoCompression is useful for already-compressed media.
    public static void ExtractArchiveSafely(string archivePath, string destinationFolder)
    {
        Directory.CreateDirectory(destinationFolder);
        string root = Path.GetFullPath(destinationFolder) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            total = checked(total + entry.Length);
            if (total > 20L * 1024 * 1024 * 1024) throw new InvalidDataException("Expanded archive exceeds the 20 GB safety limit.");
            string target = Path.GetFullPath(Path.Combine(destinationFolder, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsafe ZIP entry path.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    public static string CreateArchive(IEnumerable<string> files, string destination, CompressionLevel level)
    {
        var existing = files.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (existing.Length == 0) throw new FileNotFoundException("No files were selected for compression.");
        // Keep relative subfolder structure rather than flattening every file into the ZIP root.
        string root = Path.GetDirectoryName(existing[0])!;
        foreach (var file in existing.Skip(1))
        {
            string parent = Path.GetDirectoryName(file)!;
            while (!parent.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                   && !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)
                   && Directory.GetParent(root) is { } up)
                root = up.FullName;
        }
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.Open(destination, ZipArchiveMode.Create);
        foreach (var file in existing)
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                relative = Path.GetFileName(file);
            var extension = Path.GetExtension(file);
            bool alreadyCompressed = new[] { ".zip", ".rar", ".7z", ".gz", ".bz2", ".xz", ".jpg", ".jpeg", ".png", ".webp", ".mp3", ".mp4", ".mkv", ".mov", ".avi", ".heic" }
                .Contains(extension, StringComparer.OrdinalIgnoreCase);
            archive.CreateEntryFromFile(file, relative, alreadyCompressed ? CompressionLevel.NoCompression : level);
        }
        return destination;
    }
}
