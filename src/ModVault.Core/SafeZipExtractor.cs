using System.IO.Compression;
using System.Security.Cryptography;

namespace ModVault.Core;

public static class SafeZipExtractor
{
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string ComputeFileSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }

    public static string ResolveSafeChildPath(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidDataException($"Unsafe rooted archive entry: {relativePath}");

        var cleaned = relativePath.Replace('\\', '/').TrimStart('/');
        var segments = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new InvalidDataException($"Empty archive path: {relativePath}");

        foreach (var seg in segments)
        {
            if (seg is "." or ".." || seg.Contains(':'))
                throw new InvalidDataException($"Zip Slip traversal blocked: {relativePath}");
            var baseName = Path.GetFileNameWithoutExtension(seg);
            if (ReservedWindowsNames.Contains(baseName))
                throw new InvalidDataException($"Reserved Windows filename blocked: {relativePath}");
        }

        var fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(rootDir, Path.Combine(segments)));
        if (!candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Path escape blocked: {relativePath}");
        return candidate;
    }

    public static IReadOnlyList<(string RelativePath, long FileSize, string Sha256)> ExtractSafeZip(
        string zipPath,
        string destinationDir,
        int maxEntries = 20_000,
        long maxTotalBytes = 512L * 1024 * 1024)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > maxEntries)
            throw new InvalidDataException($"Archive exceeds max entry limit ({maxEntries}).");

        // Pre-validate EVERY entry before writing a single byte to destinationDir!
        long totalDeclared = 0;
        var validEntries = new List<(ZipArchiveEntry Entry, string RelPath)>();
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/'))
                continue; // directory entry
            _ = ResolveSafeChildPath(destinationDir, entry.FullName);
            totalDeclared += entry.Length;
            if (totalDeclared > maxTotalBytes)
                throw new InvalidDataException($"Archive exceeds max uncompressed size ({maxTotalBytes} bytes).");
            validEntries.Add((entry, entry.FullName.Replace('\\', '/').TrimStart('/')));
        }

        Directory.CreateDirectory(destinationDir);
        var extracted = new List<(string RelativePath, long FileSize, string Sha256)>();
        long actualWritten = 0;
        var buffer = new byte[65536];

        foreach (var (entry, relPath) in validEntries)
        {
            var destPath = ResolveSafeChildPath(destinationDir, relPath);
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            using var src = entry.Open();
            using var dst = File.Create(destPath);
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long entryBytes = 0;
            int read;
            while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
            {
                actualWritten += read;
                entryBytes += read;
                if (actualWritten > maxTotalBytes)
                    throw new InvalidDataException($"Zip bomb detected: decompressed size exceeded {maxTotalBytes} bytes.");
                dst.Write(buffer, 0, read);
                hasher.AppendData(buffer, 0, read);
            }
            var sha = Convert.ToHexStringLower(hasher.GetHashAndReset());
            extracted.Add((relPath, entryBytes, sha));
        }

        return extracted;
    }
}
