using System.Runtime.InteropServices;

namespace ModVault.Core;

public static class NativeFileLinker
{
    public const string TempPrefix = ".mv_stage_";

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, nint lpSecurityAttributes);

    private static readonly HashSet<string> EditedByGames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ini", ".cfg", ".conf", ".config", ".json", ".xml", ".txt", ".lua", ".yaml", ".yml", ".toml", ".csv", ".log", ".sav", ".db", ".dat"
    };

    /// <summary>
    /// A hard link shares its content with the stored mod, so only large files that games do not rewrite are linked.
    /// </summary>
    public static bool IsSafeToLink(string relativePath, long size) =>
        size >= 1024 * 1024 && !EditedByGames.Contains(Path.GetExtension(relativePath));

    /// <summary>
    /// Deploys a file via NTFS hardlink when on the same Windows volume (zero extra disk space, no Admin needed),
    /// transparently falling back to atomic temp-file + move copy when cross-volume or non-Windows.
    /// </summary>
    public static string DeployFileAtomic(string sourcePath, string targetPath, bool preferHardlink = true)
    {
        var src = Path.GetFullPath(sourcePath);
        var dst = Path.GetFullPath(targetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);

        // Windows refuses to replace a read-only file. Players set the flag on purpose, so the new file gets it too;
        // it is then copied, because a hard link would make the stored mod read-only as well.
        var readOnly = SetReadOnly(dst, false);
        var tempPath = Path.Combine(Path.GetDirectoryName(dst)!, $"{TempPrefix}{Guid.NewGuid():N}.tmp");
        try
        {
            if (preferHardlink && !readOnly && OperatingSystem.IsWindows() && IsSameVolume(src, dst))
            {
                if (CreateHardLinkW(tempPath, src, nint.Zero))
                {
                    File.Move(tempPath, dst, overwrite: true);
                    return "Hardlink";
                }
            }

            // Fallback: buffered copy into sibling temp file + atomic rename
            File.Copy(src, tempPath, overwrite: true);
            File.SetAttributes(tempPath, FileAttributes.Normal);
            File.Move(tempPath, dst, overwrite: true);
            return "Copy";
        }
        finally
        {
            if (readOnly) SetReadOnly(dst, true);
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    /// <summary>Deletes a file even if it is read-only. If that fails, the flag is put back.</summary>
    public static void DeleteFile(string path)
    {
        var readOnly = SetReadOnly(path, false);
        try { File.Delete(path); }
        catch when (readOnly)
        {
            SetReadOnly(path, true);
            throw;
        }
    }

    /// <summary>Returns true if the flag of an existing file had to be changed.</summary>
    private static bool SetReadOnly(string path, bool value)
    {
        if (!File.Exists(path)) return false;
        var old = File.GetAttributes(path);
        var wanted = value ? old | FileAttributes.ReadOnly : old & ~FileAttributes.ReadOnly;
        if (wanted == old) return false;
        File.SetAttributes(path, wanted);
        return true;
    }

    private static bool IsSameVolume(string a, string b)
    {
        var ra = Path.GetPathRoot(a);
        var rb = Path.GetPathRoot(b);
        return !string.IsNullOrEmpty(ra) && string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase);
    }
}
