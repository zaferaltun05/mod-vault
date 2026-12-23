using System.IO.Compression;
using System.Text;
using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

public sealed class SafeZipExtractorTests : IDisposable
{
    private readonly string _root;

    public SafeZipExtractorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"mv-zip-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { }
        }
    }

    private string MakeZip(string name, Dictionary<string, string> entries)
    {
        var path = Path.Combine(_root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (k, v) in entries)
        {
            var e = zip.CreateEntry(k);
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write(v);
        }
        return path;
    }

    [Fact]
    public void BlocksUnixZipSlipTraversal_BeforeWritingAnything()
    {
        var evil = MakeZip("evil-unix.zip", new() { ["../../../Windows/evil.dll"] = "BAD" });
        var stage = Path.Combine(_root, "stage1");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(evil, stage));
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void BlocksWindowsBackslashZipSlipTraversal()
    {
        var evil = MakeZip("evil-win.zip", new() { ["..\\..\\outside.txt"] = "BAD" });
        var stage = Path.Combine(_root, "stage2");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(evil, stage));
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void BlocksDriveLetterRootedPath()
    {
        var evil = MakeZip("evil-drive.zip", new() { ["C:\\Temp\\pwn.txt"] = "BAD" });
        var stage = Path.Combine(_root, "stage3");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(evil, stage));
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void BlocksUncNetworkPath()
    {
        var evil = MakeZip("evil-unc.zip", new() { ["\\\\server\\share\\file.txt"] = "BAD" });
        var stage = Path.Combine(_root, "stage4");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(evil, stage));
    }

    [Theory]
    [InlineData("CON.txt")]
    [InlineData("config/NUL.ini")]
    [InlineData("scripts/COM1.lua")]
    [InlineData("LPT9")]
    public void BlocksReservedWindowsDeviceNames(string entryPath)
    {
        var evil = MakeZip($"evil-{Guid.NewGuid():N}.zip", new() { [entryPath] = "x" });
        var stage = Path.Combine(_root, $"stage-{Guid.NewGuid():N}");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(evil, stage));
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void BlocksEntryCountExceedingLimit()
    {
        var dict = new Dictionary<string, string>();
        for (int i = 0; i < 12; i++) dict[$"f{i}.txt"] = "ok";
        var zip = MakeZip("many.zip", dict);
        var stage = Path.Combine(_root, "stage-many");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(zip, stage, maxEntries: 10));
        Assert.False(Directory.Exists(stage));
    }

    [Fact]
    public void BlocksZipBombExceedingMaxTotalBytes()
    {
        var bigPayload = new string('A', 20_000);
        var zip = MakeZip("bomb.zip", new() { ["huge.txt"] = bigPayload });
        var stage = Path.Combine(_root, "stage-bomb");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(zip, stage, maxTotalBytes: 4096));
    }

    [Fact]
    public void ExtractsTurkishUtf8FilenamesAndContentsWithAccurateSha256()
    {
        var zip = MakeZip("turkish.zip", new()
        {
            ["ayarlar/görüntü_çözünürlük.ini"] = "Başlık=Şövalye Zırhı İğne\n",
            ["metin/açıklama.txt"] = "Türkçe karakter testi: çğıöşüÇĞIÖŞÜ"
        });
        var stage = Path.Combine(_root, "stage-tr");
        var files = SafeZipExtractor.ExtractSafeZip(zip, stage);

        Assert.Equal(2, files.Count);
        foreach (var (rel, size, sha) in files)
        {
            var full = SafeZipExtractor.ResolveSafeChildPath(stage, rel);
            Assert.True(File.Exists(full));
            Assert.Equal(new FileInfo(full).Length, size);
            Assert.Equal(SafeZipExtractor.ComputeFileSha256(full), sha);
        }
        var iniText = File.ReadAllText(SafeZipExtractor.ResolveSafeChildPath(stage, "ayarlar/görüntü_çözünürlük.ini"), Encoding.UTF8);
        Assert.Contains("Şövalye Zırhı", iniText);
    }

    [Fact]
    public void CorruptZipThrowsInvalidDataException()
    {
        var bad = Path.Combine(_root, "corrupt.zip");
        File.WriteAllText(bad, "NOT_A_REAL_ZIP_ARCHIVE");
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ExtractSafeZip(bad, Path.Combine(_root, "stage-bad")));
    }

    [Fact]
    public void ResolveSafeChildPathRejectsColonInSegment()
    {
        Assert.Throws<InvalidDataException>(() => SafeZipExtractor.ResolveSafeChildPath(_root, "sub/file.txt:ads"));
    }
}
