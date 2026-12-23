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

    private static readonly char[] InvalidNameChars = [.. "<>:\"|?*", .. Enumerable.Range(0, 32).Select(i => (char)i)];

    private static InvalidDataException Unsafe(string message, string path) => VaultError.Data("unsafeName", message, path);

    public static string ComputeFileSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(fs));
    }

    public static string ResolveSafeChildPath(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw Unsafe($"Unsafe rooted archive entry: {relativePath}", relativePath);

        var cleaned = relativePath.Replace('\\', '/').TrimStart('/');
        var segments = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw Unsafe($"Empty archive path: {relativePath}", relativePath);

        foreach (var seg in segments)
        {
            if (seg is "." or ".." || seg.Contains(':'))
                throw Unsafe($"Zip Slip traversal blocked: {relativePath}", relativePath);
            // Windows drops a trailing dot or space, so two different names could become the same file.
            if (seg[^1] is '.' or ' ' || seg.IndexOfAny(InvalidNameChars) >= 0)
                throw Unsafe($"Filename not possible on Windows: {relativePath}", relativePath);
            // Everything after the first dot is ignored for device names: "nul.tar.gz" is still NUL.
            if (ReservedWindowsNames.Contains(seg.Split('.')[0].TrimEnd()))
                throw Unsafe($"Reserved Windows filename blocked: {relativePath}", relativePath);
        }

        var fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(rootDir, Path.Combine(segments)));
        if (!candidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw Unsafe($"Path escape blocked: {relativePath}", relativePath);
        return candidate;
    }

    public static IReadOnlyList<(string RelativePath, long FileSize, string Sha256)> ExtractSafeZip(
        string zipPath,
        string destinationDir,
        int maxEntries = 20_000,
        long maxTotalBytes = 512L * 1024 * 1024,
        bool stripTopFolder = false)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        if (zip.Entries.Count > maxEntries)
            throw VaultError.Data("archiveTooLarge", $"Archive exceeds max entry limit ({maxEntries}).");

        // Pre-validate EVERY entry before writing a single byte to destinationDir!
        long totalDeclared = 0;
        var validEntries = new List<(ZipArchiveEntry Entry, string RelPath)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).ToList();
        var top = stripTopFolder ? CommonTopFolder(files) : "";
        foreach (var entry in files)
        {
            _ = ResolveSafeChildPath(destinationDir, entry.FullName);
            var rel = string.Join('/', entry.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))[top.Length..];
            if (!names.Add(rel))
                throw VaultError.Data("archiveDuplicate", $"The archive contains '{rel}' more than once.", rel);
            totalDeclared += entry.Length;
            if (totalDeclared > maxTotalBytes)
                throw VaultError.Data("archiveTooLarge", $"Archive exceeds max uncompressed size ({maxTotalBytes} bytes).");
            validEntries.Add((entry, rel));
        }
        RequireFreeSpace(destinationDir, totalDeclared);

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

    private static string CommonTopFolder(List<ZipArchiveEntry> files)
    {
        var tops = files.Select(f => f.FullName.Replace('\\', '/')).Select(n => n.IndexOf('/') is > 0 and var i ? n[..(i + 1)] : "")
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return tops.Count == 1 ? tops[0] : "";
    }

    private static void RequireFreeSpace(string directory, long needed)
    {
        const long Reserve = 256L * 1024 * 1024;
        var root = Path.GetPathRoot(Path.GetFullPath(directory));
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return; // a network share does not report its space this way
        if (new DriveInfo(root).AvailableFreeSpace < needed + Reserve)
            throw VaultError.With(new IOException("There is not enough free space on the ModVault drive."), "diskFull");
    }
}
