using System.Globalization;
using System.Text;

namespace CodingAssistant.Domain.Changes;

/// <summary>Writes changed files as a patch that <c>git apply</c> reads. The same files always give the same patch.</summary>
public static class UnifiedPatch
{
    private const int Context = 3;

    /// <summary>Above this, the lines between the first and the last difference are shown as replaced instead of compared.</summary>
    private const long MaxCompared = 4_000_000;

    private readonly record struct Line(char Mark, string Text);

    public static string Write(IEnumerable<ChangedFile> files)
    {
        var patch = new StringBuilder();
        foreach (var file in files)
        {
            patch.Append(CultureInfo.InvariantCulture, $"diff --git a/{file.Path} b/{file.Path}\n");
            patch.Append(file.Before is null ? "new file mode 100644\n--- /dev/null\n" : $"--- a/{file.Path}\n").Append("+++ b/").Append(file.Path).Append('\n');
            Hunks(patch, Compare(Split(file.Before ?? ""), Split(file.After)));
        }

        return patch.ToString();
    }

    private static List<string> Split(string text)
    {
        var lines = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end + 1;
            lines.Add(text[start..end]);
            start = end;
        }

        return lines;
    }

    private static List<Line> Compare(List<string> before, List<string> after)
    {
        var head = 0;
        while (head < before.Count && head < after.Count && before[head] == after[head])
        {
            head++;
        }

        var tail = 0;
        while (tail < before.Count - head && tail < after.Count - head && before[^(tail + 1)] == after[^(tail + 1)])
        {
            tail++;
        }

        List<Line> lines = [.. before.Take(head).Select(l => new Line(' ', l))];
        Middle(lines, before.GetRange(head, before.Count - head - tail), after.GetRange(head, after.Count - head - tail));
        lines.AddRange(before.Skip(before.Count - tail).Select(l => new Line(' ', l)));
        return lines;
    }

    private static void Middle(List<Line> lines, List<string> before, List<string> after)
    {
        if ((long)before.Count * after.Count > MaxCompared)
        {
            lines.AddRange(before.Select(l => new Line('-', l)));
            lines.AddRange(after.Select(l => new Line('+', l)));
            return;
        }

        // The length of the longest common part of what follows each pair of positions.
        var common = new int[before.Count + 1, after.Count + 1];
        for (var x = before.Count - 1; x >= 0; x--)
        {
            for (var y = after.Count - 1; y >= 0; y--)
            {
                common[x, y] = before[x] == after[y] ? common[x + 1, y + 1] + 1 : Math.Max(common[x + 1, y], common[x, y + 1]);
            }
        }

        for (int x = 0, y = 0; x < before.Count || y < after.Count;)
        {
            if (x < before.Count && y < after.Count && before[x] == after[y])
            {
                lines.Add(new Line(' ', before[x++]));
                y++;
            }
            else if (x < before.Count && (y == after.Count || common[x + 1, y] >= common[x, y + 1]))
            {
                lines.Add(new Line('-', before[x++]));
            }
            else
            {
                lines.Add(new Line('+', after[y++]));
            }
        }
    }

    private static void Hunks(StringBuilder patch, List<Line> lines)
    {
        int before = 0, after = 0, done = 0;
        while (lines.FindIndex(done, l => l.Mark != ' ') is >= 0 and var first)
        {
            var start = Math.Max(done, first - Context);
            var last = first;
            while (lines.FindIndex(last + 1, l => l.Mark != ' ') is >= 0 and var next && next - last <= (2 * Context) + 1)
            {
                last = next;
            }

            var end = Math.Min(lines.Count, last + 1 + Context);
            before += start - done;
            after += start - done;
            var hunk = lines.GetRange(start, end - start);
            int removed = hunk.Count(l => l.Mark != '+'), added = hunk.Count(l => l.Mark != '-');
            patch.Append(CultureInfo.InvariantCulture, $"@@ -{(removed == 0 ? before : before + 1)},{removed} +{(added == 0 ? after : after + 1)},{added} @@\n");
            foreach (var line in hunk)
            {
                patch.Append(line.Mark).Append(line.Text);
                if (!line.Text.EndsWith('\n'))
                {
                    patch.Append("\n\\ No newline at end of file\n");
                }
            }

            (before, after, done) = (before + removed, after + added, end);
        }
    }
}
