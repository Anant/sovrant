#pragma warning disable CA1814 // a table is what the algorithm needs
namespace Sovrant.Runtime.Skills;

/// <summary>The lines that changed, with two unchanged lines around them.</summary>
internal static class LineDiff
{
    private const int MaxLines = 2000;

    public static IReadOnlyList<string> Of(string before, string after)
    {
        var a = before.ReplaceLineEndings("\n").Split('\n');
        var b = after.ReplaceLineEndings("\n").Split('\n');
        if (a.Length > MaxLines || b.Length > MaxLines)
            return ["  Too long to compare here. Read the new file before you update."];

        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
        {
            for (var j = b.Length - 1; j >= 0; j--)
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        }

        var lines = new List<string>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            if (i < a.Length && j < b.Length && a[i] == b[j])
            {
                lines.Add("  " + a[i]);
                i++;
                j++;
            }
            else if (i < a.Length && (j >= b.Length || common[i + 1, j] >= common[i, j + 1]))
                lines.Add("- " + a[i++]);
            else
                lines.Add("+ " + b[j++]);
        }

        var keep = lines.Select((_, i) => Enumerable.Range(Math.Max(0, i - 2), Math.Min(lines.Count - 1, i + 2) - Math.Max(0, i - 2) + 1)
            .Any(k => lines[k][0] != ' ')).ToList();
        return lines.Where((_, i) => keep[i]).ToList();
    }
}
