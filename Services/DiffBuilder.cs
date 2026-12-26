using System.Text.RegularExpressions;
using GitManager.Models;

namespace GitManager.Services;

public static partial class DiffBuilder
{
    private const int MaxPreviewRows = 10000;

    public static List<DiffRow> Build(FileComparison comparison)
    {
        string[] before = Lines(comparison.Before), after = Lines(comparison.After);
        List<DiffRow> rows = [];
        int oldIndex = 0, newIndex = 0;
        bool truncated = false;
        List<(int Number, string Text)> removed = [], added = [];
        void Flush()
        {
            int count = Math.Max(removed.Count, added.Count);
            for (int i = 0; i < count; i++)
            {
                if (rows.Count >= MaxPreviewRows) { truncated = true; break; }
                var oldLine = i < removed.Count ? removed[i] : (0, "");
                var newLine = i < added.Count ? added[i] : (0, "");
                rows.Add(new(oldLine.Item1 == 0 ? "" : oldLine.Item1.ToString(), oldLine.Item2, newLine.Item1 == 0 ? "" : newLine.Item1.ToString(), newLine.Item2, i < removed.Count, i < added.Count));
            }
            removed.Clear(); added.Clear();
        }
        void UnchangedUntil(int oldEnd, int newEnd)
        {
            while (oldIndex < oldEnd && newIndex < newEnd)
            {
                if (rows.Count >= MaxPreviewRows) { truncated = true; break; }
                rows.Add(new((oldIndex + 1).ToString(), before[oldIndex++], (newIndex + 1).ToString(), after[newIndex++]));
            }
        }
        if (comparison.Patch.Length > 0)
        {
            bool inHunk = false;
            foreach (string line in Lines(comparison.Patch))
            {
                var match = Hunk().Match(line);
                if (match.Success)
                {
                    Flush();
                    int oldRaw = int.Parse(match.Groups[1].Value);
                    int oldCount = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1;
                    int newRaw = int.Parse(match.Groups[3].Value);
                    int newCount = match.Groups[4].Success ? int.Parse(match.Groups[4].Value) : 1;
                    int oldStart = oldCount == 0 ? Math.Clamp(oldRaw, 0, before.Length) : Math.Max(0, oldRaw - 1);
                    int newStart = newCount == 0 ? Math.Clamp(newRaw, 0, after.Length) : Math.Max(0, newRaw - 1);
                    UnchangedUntil(Math.Min(oldStart, before.Length), Math.Min(newStart, after.Length));
                    oldIndex = oldStart; newIndex = newStart; inHunk = true;
                    continue;
                }
                if (!inHunk || line.Length == 0) continue;
                if (rows.Count + Math.Max(removed.Count, added.Count) >= MaxPreviewRows) { truncated = true; continue; }
                if (line[0] == '-') removed.Add((++oldIndex, line[1..]));
                else if (line[0] == '+') added.Add((++newIndex, line[1..]));
                else if (line[0] == ' ')
                {
                    Flush();
                    if (rows.Count >= MaxPreviewRows) { truncated = true; continue; }
                    rows.Add(new((++oldIndex).ToString(), line[1..], (++newIndex).ToString(), line[1..]));
                }
            }
            Flush();
        }
        if (before.SequenceEqual(after) || comparison.Patch.Length > 0) UnchangedUntil(before.Length, after.Length);
        while (oldIndex < before.Length)
        {
            if (rows.Count + removed.Count >= MaxPreviewRows) { truncated = true; break; }
            removed.Add((oldIndex + 1, before[oldIndex++]));
        }
        while (newIndex < after.Length)
        {
            if (rows.Count + added.Count >= MaxPreviewRows) { truncated = true; break; }
            added.Add((newIndex + 1, after[newIndex++]));
        }
        Flush();
        if (truncated) rows.Add(new("", "仅预览前 10000 行", "", "仅预览前 10000 行"));
        return rows;
    }

    private static string[] Lines(string text)
    {
        if (text.Length == 0) return [];
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }
    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex Hunk();
}
