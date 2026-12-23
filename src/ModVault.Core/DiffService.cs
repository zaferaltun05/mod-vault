using System.Text;

namespace ModVault.Core;

public static class DiffService
{
    public const int MaxBytes = 4 * 1024 * 1024;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ini", ".json", ".xml", ".cfg", ".conf", ".txt", ".lua", ".yaml", ".yml", ".toml", ".csv", ".md"
    };

    public static bool IsLikelyBinary(byte[] bytes, string relativePath)
    {
        var checkLen = Math.Min(bytes.Length, 4096);
        for (int i = 0; i < checkLen; i++)
        {
            if (bytes[i] == 0) return true;
        }
        if (TextExtensions.Contains(Path.GetExtension(relativePath)))
            return false;
        // Heuristic: >15% non-printable control chars -> binary
        int ctrl = 0;
        for (int i = 0; i < checkLen; i++)
        {
            var b = bytes[i];
            if (b < 32 && b is not (9 or 10 or 13)) ctrl++;
        }
        return checkLen > 0 && (double)ctrl / checkLen > 0.15;
    }

    public static SideBySideDiff ComputeSideBySide(
        string relativePath,
        string leftLabel,
        byte[] leftBytes,
        string rightLabel,
        byte[] rightBytes)
    {
        if (IsLikelyBinary(leftBytes, relativePath) || IsLikelyBinary(rightBytes, relativePath))
        {
            return new SideBySideDiff(relativePath, leftLabel, rightLabel, IsBinary: true, 0, 0, 0, []);
        }

        var leftLines = SplitLines(Encoding.UTF8.GetString(leftBytes).TrimStart('\uFEFF'));
        var rightLines = SplitLines(Encoding.UTF8.GetString(rightBytes).TrimStart('\uFEFF'));

        // Guard against huge files for LCS DP table
        if (leftLines.Length > 1500 || rightLines.Length > 1500)
        {
            return ComputeLinearFallback(relativePath, leftLabel, leftLines, rightLabel, rightLines);
        }

        int n = leftLines.Length, m = rightLines.Length;
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                lcs[i, j] = string.Equals(leftLines[i], rightLines[j], StringComparison.Ordinal)
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        var result = new List<DiffLine>();
        int li = 0, ri = 0;
        int added = 0, removed = 0, changed = 0;

        while (li < n || ri < m)
        {
            if (li < n && ri < m && string.Equals(leftLines[li], rightLines[ri], StringComparison.Ordinal))
            {
                result.Add(new DiffLine(li + 1, leftLines[li], ri + 1, rightLines[ri], "Unchanged"));
                li++;
                ri++;
            }
            else if (li < n && ri < m && lcs[li + 1, ri] == lcs[li, ri + 1])
            {
                // Pairwise modification on same row
                result.Add(new DiffLine(li + 1, leftLines[li], ri + 1, rightLines[ri], "Changed"));
                changed++;
                li++;
                ri++;
            }
            else if (ri < m && (li == n || lcs[li, ri + 1] >= lcs[li + 1, ri]))
            {
                result.Add(new DiffLine(null, null, ri + 1, rightLines[ri], "Added"));
                added++;
                ri++;
            }
            else
            {
                result.Add(new DiffLine(li + 1, leftLines[li], null, null, "Removed"));
                removed++;
                li++;
            }
        }

        return new SideBySideDiff(relativePath, leftLabel, rightLabel, IsBinary: false, added, removed, changed, result);
    }

    private static SideBySideDiff ComputeLinearFallback(
        string relativePath, string leftLabel, string[] leftLines, string rightLabel, string[] rightLines)
    {
        var max = Math.Min(Math.Max(leftLines.Length, rightLines.Length), 500);
        var result = new List<DiffLine>(max);
        int added = 0, removed = 0, changed = 0;
        for (int i = 0; i < max; i++)
        {
            var l = i < leftLines.Length ? leftLines[i] : null;
            var r = i < rightLines.Length ? rightLines[i] : null;
            if (l is not null && r is not null)
            {
                var eq = string.Equals(l, r, StringComparison.Ordinal);
                if (!eq) changed++;
                result.Add(new DiffLine(i + 1, l, i + 1, r, eq ? "Unchanged" : "Changed"));
            }
            else if (l is null)
            {
                added++;
                result.Add(new DiffLine(null, null, i + 1, r, "Added"));
            }
            else
            {
                removed++;
                result.Add(new DiffLine(i + 1, l, null, null, "Removed"));
            }
        }
        return new SideBySideDiff(relativePath, leftLabel, rightLabel, IsBinary: false, added, removed, changed, result,
            IsTruncated: Math.Max(leftLines.Length, rightLines.Length) > max);
    }

    private static string[] SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }
}
