using System.Text;
using System.Text.RegularExpressions;

namespace Sovrant.Rendering;

/// <summary>
/// Completes the last lines of a reply that is still arriving, so that half-written marks such as <c>**</c>,
/// <c>#</c> or the first row of a table are never shown as plain characters. The reply itself is not changed.
/// </summary>
public static partial class UnfinishedMarkdown
{
    [GeneratedRegex(@"^\s*(?:(?:>|[-*+]|\d{1,9}[.)])\s+)*(?<fence>`{3,}|~{3,})(?<rest>.*)$")]
    private static partial Regex FenceLine();

    // A line that is only marks so far: "##", "-", "1.", "---", "``". The next characters decide what it is.
    [GeneratedRegex(@"^\s*(?:>\s*)*(?:#{1,6}|[-*+]|\d{1,9}[.)]|[-=*_]+|`{1,2}|~+|\|)?\s*$")]
    private static partial Regex OnlyMarks();

    // What comes before the words on a line: quote, list, task and heading marks.
    [GeneratedRegex(@"^\s*(?:(?:>|[-*+]|\d{1,9}[.)])\s+)*(?:#{1,6}\s+)?(?:\[[ xX]\]\s+)?")]
    private static partial Regex LineStart();

    [GeneratedRegex(@"^\s*\|(?:\s*:?-+:?\s*\|)+\s*$")]
    private static partial Regex TableDivider();

    /// <summary>Returns <paramref name="text"/> with its unfinished end completed or left out.</summary>
    public static string Tidy(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return text;

        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        if (OpenFence(lines) is { } fence)
        {
            // The closing fence may have arrived in part; it is not a line of code.
            var last = lines[^1].Trim();
            if (last.Length > 0 && last.Length < fence.Length && last.All(c => c == fence[0]))
                lines.RemoveAt(lines.Count - 1);
            return string.Join('\n', lines);
        }

        if (OnlyMarks().IsMatch(lines[^1]))
            lines[^1] = string.Empty;

        var row = TidyTable(lines);
        TidyWords(lines, row);
        return string.Join('\n', lines);
    }

    private static string? OpenFence(List<string> lines)
    {
        string? open = null;
        foreach (var line in lines)
        {
            if (FenceLine().Match(line) is not { Success: true } match) continue;
            var fence = match.Groups["fence"].Value;
            var rest = match.Groups["rest"].Value;
            if (open is null)
            {
                if (fence[0] == '~' || !rest.Contains('`', StringComparison.Ordinal)) open = fence;
            }
            else if (fence[0] == open[0] && fence.Length >= open.Length && string.IsNullOrWhiteSpace(rest))
            {
                open = null;
            }
        }
        return open;
    }

    /// <summary>
    /// Until its divider line is there, a table is only text with bars in it. Leaves the heading row out while it
    /// is being written, then supplies the divider. Returns true when the last line is a row of a table.
    /// </summary>
    private static bool TidyTable(List<string> lines)
    {
        var first = lines.Count;
        while (first > 0 && lines[first - 1].TrimStart().StartsWith('|', StringComparison.Ordinal)) first--;

        // A finished line leaves an empty one after it.
        var ended = first == lines.Count && lines.Count > 1 && lines[^1].Length == 0;
        if (ended)
        {
            first--;
            while (first > 0 && lines[first - 1].TrimStart().StartsWith('|', StringComparison.Ordinal)) first--;
        }

        var rows = lines.Count - first - (ended ? 1 : 0);
        if (rows == 0) return false;
        if (rows == 1 && !ended)
        {
            lines[first] = string.Empty;
            return false;
        }

        if (rows == 1 || (rows == 2 && !ended))
        {
            var divider = rows == 2 ? lines[first + 1].Trim() : string.Empty;
            if (divider.Any(c => c is not ('|' or '-' or ':' or ' '))) return !ended;

            var cells = Math.Max(1, lines[first].Trim().Trim('|').Split('|').Length);
            lines.RemoveRange(first + 1, lines.Count - first - 1);
            lines.Add("|" + string.Concat(Enumerable.Repeat("---|", cells)));
            return false;
        }

        return !ended && TableDivider().IsMatch(lines[first + 1]);
    }

    private static void TidyWords(List<string> lines, bool lastIsTableRow)
    {
        var last = lines.Count - 1;
        if (lines[last].Length == 0) return;

        int first, start;
        if (lastIsTableRow)
        {
            first = last;
            start = lines[last].LastIndexOf('|', StringComparison.Ordinal) + 1;
        }
        else
        {
            // Bold text can run over several lines of one paragraph, but not into the next list item.
            first = last;
            while (first > 0 && LineStart().Match(lines[first]).Length == 0 && lines[first - 1].Trim().Length > 0) first--;
            start = LineStart().Match(lines[first]).Length;
        }

        var words = string.Join('\n', lines.Skip(first));
        lines.RemoveRange(first, lines.Count - first);
        lines.Add(string.Concat(words.AsSpan(0, start), CloseMarks(words[start..])));
    }

    /// <summary>Closes bold, italic, struck-out and code text, and shows an unfinished link as its words.</summary>
    private static string CloseMarks(string words)
    {
        // A run of marks at the very end either opens nothing yet or closes what is closed below anyway.
        var text = words.TrimEnd();
        if (!text.EndsWith('\\', StringComparison.Ordinal)) text = text.TrimEnd('*', '_', '~');

        var result = new StringBuilder(text.Length + 8);
        var open = new Stack<(char Mark, int Count, int At)>();
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                result.Append(c).Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`')
            {
                var run = RunLength(text, i);
                var end = FindRun(text, i + run, run);
                if (end >= 0)
                {
                    result.Append(text, i, end + run - i);
                    i = end + run;
                    continue;
                }

                var code = text[(i + run)..].TrimEnd('`').TrimEnd();
                if (code.Length > 0)
                    result.Append('`', run).Append(code).Append('`', run);
                break;
            }

            if (c is '*' or '_' or '~')
            {
                var run = RunLength(text, i);
                var before = i > 0 ? text[i - 1] : ' ';
                var after = i + run < text.Length ? text[i + run] : ' ';
                result.Append(c, run);
                i += run;
                if (c == '~' && run < 2) continue;

                var left = run;
                if (!char.IsWhiteSpace(before) && !(c == '_' && char.IsLetterOrDigit(after)))
                {
                    while (left > 0 && open.TryPeek(out var top) && top.Mark == c)
                    {
                        open.Pop();
                        if (top.Count > left) open.Push(top with { Count = top.Count - left });
                        left -= Math.Min(left, top.Count);
                    }
                }
                if (left > 0 && !char.IsWhiteSpace(after) && !(c == '_' && char.IsLetterOrDigit(before)))
                    open.Push((c, left, result.Length));
                continue;
            }

            if (c == '[' || (c == '!' && i + 1 < text.Length && text[i + 1] == '['))
            {
                var bracket = c == '[' ? i : i + 1;
                var close = text.IndexOf(']', bracket, StringComparison.Ordinal);
                var finished = close >= 0 && close + 1 < text.Length
                    && (text[close + 1] != '(' || text.IndexOf(')', close, StringComparison.Ordinal) >= 0);
                if (!finished)
                {
                    if (c == '!') break;
                    if (close >= 0) text = text[..close];
                    i++;
                    continue;
                }
            }

            result.Append(c);
            i++;
        }

        while (result.Length > 0 && char.IsWhiteSpace(result[^1])) result.Length--;
        while (open.TryPop(out var mark))
        {
            if (result.Length <= mark.At) result.Length = Math.Max(0, mark.At - mark.Count);
            else result.Append(mark.Mark, mark.Count);
        }
        return result.ToString();
    }

    private static int RunLength(string text, int start)
    {
        var end = start;
        while (end < text.Length && text[end] == text[start]) end++;
        return end - start;
    }

    private static int FindRun(string text, int from, int length)
    {
        for (var i = text.IndexOf('`', from, StringComparison.Ordinal); i >= 0; i = text.IndexOf('`', i, StringComparison.Ordinal))
        {
            var run = RunLength(text, i);
            if (run == length) return i;
            i += run;
            if (i >= text.Length) return -1;
        }
        return -1;
    }
}
