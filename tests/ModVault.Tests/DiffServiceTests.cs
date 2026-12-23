using System.Text;
using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

public sealed class DiffServiceTests
{
    [Fact]
    public void IdenticalFilesProduceZeroChanges()
    {
        var data = Encoding.UTF8.GetBytes("[Display]\nResolution=1920x1080\n");
        var diff = DiffService.ComputeSideBySide("config/graphics.ini", "A", data, "B", data);
        Assert.False(diff.IsBinary);
        Assert.Equal(0, diff.AddedCount);
        Assert.Equal(0, diff.RemovedCount);
        Assert.Equal(0, diff.ChangedCount);
        Assert.All(diff.Lines, l => Assert.Equal("Unchanged", l.Kind));
    }

    [Fact]
    public void DetectsAddedLines()
    {
        var left = Encoding.UTF8.GetBytes("line1\nline2\n");
        var right = Encoding.UTF8.GetBytes("line1\nline2\nline3\n");
        var diff = DiffService.ComputeSideBySide("test.ini", "Left", left, "Right", right);
        Assert.Equal(1, diff.AddedCount);
        Assert.Equal(0, diff.RemovedCount);
        Assert.Contains(diff.Lines, l => l.Kind == "Added" && l.RightText == "line3");
    }

    [Fact]
    public void DetectsRemovedLines()
    {
        var left = Encoding.UTF8.GetBytes("a=1\nb=2\nc=3\n");
        var right = Encoding.UTF8.GetBytes("a=1\nc=3\n");
        var diff = DiffService.ComputeSideBySide("test.ini", "Left", left, "Right", right);
        Assert.Equal(1, diff.RemovedCount);
        Assert.Contains(diff.Lines, l => l.Kind == "Removed" && l.LeftText == "b=2");
    }

    [Fact]
    public void PairsAdjacentRemoveAndAddAsChangedLine()
    {
        var left = Encoding.UTF8.GetBytes("[Display]\nShadows=Medium\nBloom=true\n");
        var right = Encoding.UTF8.GetBytes("[Display]\nShadows=Ultra\nBloom=true\n");
        var diff = DiffService.ComputeSideBySide("config/graphics.ini", "Vanilla", left, "HDPack", right);
        Assert.Equal(1, diff.ChangedCount);
        Assert.Contains(diff.Lines, l => l.Kind == "Changed" && l.LeftText == "Shadows=Medium" && l.RightText == "Shadows=Ultra");
    }

    [Fact]
    public void PreservesTurkishUtf8CharactersInJsonAndIniDiff()
    {
        var left = Encoding.UTF8.GetBytes("{\"title\":\"Şövalye\",\"desc\":\"İlk sürüm\"}\n");
        var right = Encoding.UTF8.GetBytes("{\"title\":\"Şövalye\",\"desc\":\"Güncel sürüm çğıöşü\"}\n");
        var diff = DiffService.ComputeSideBySide("locale/tr.json", "ModA", left, "ModB", right);
        Assert.False(diff.IsBinary);
        Assert.Equal(1, diff.ChangedCount);
        Assert.Contains(diff.Lines, l => (l.RightText ?? "").Contains("çğıöşü"));
    }

    [Fact]
    public void DetectsBinaryContentViaNullBytes()
    {
        var left = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02 };
        var right = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x09 };
        var diff = DiffService.ComputeSideBySide("textures/armor.dds", "ModA", left, "ModB", right);
        Assert.True(diff.IsBinary);
        Assert.Empty(diff.Lines);
    }

    [Fact]
    public void HandlesLargeFilesGracefullyWithFallback()
    {
        var sb1 = new StringBuilder();
        var sb2 = new StringBuilder();
        for (int i = 0; i < 450; i++)
        {
            sb1.AppendLine($"row_{i}=left");
            sb2.AppendLine(i == 200 ? $"row_{i}=CHANGED" : $"row_{i}=left");
        }
        var diff = DiffService.ComputeSideBySide("big.cfg", "L", Encoding.UTF8.GetBytes(sb1.ToString()), "R", Encoding.UTF8.GetBytes(sb2.ToString()));
        Assert.False(diff.IsBinary);
        Assert.True(diff.ChangedCount >= 1);
    }
}
