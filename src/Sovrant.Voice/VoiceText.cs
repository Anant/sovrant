namespace Sovrant.Voice;

/// <summary>Puts spoken words into a message box.</summary>
public static class VoiceText
{
    /// <summary>
    /// Adds <paramref name="spoken"/> at <paramref name="caret"/>, with a space where one is needed.
    /// Returns the new text and where the cursor belongs.
    /// </summary>
    public static (string Text, int Caret) Insert(string? current, int caret, string? spoken)
    {
        current ??= string.Empty;
        caret = Math.Clamp(caret, 0, current.Length);
        var words = spoken?.Trim() ?? string.Empty;
        if (words.Length == 0) return (current, caret);

        var before = current[..caret];
        var after = current[caret..];
        if (before.Length > 0 && !char.IsWhiteSpace(before[^1])) words = " " + words;
        var end = before.Length + words.Length;
        if (after.Length > 0 && !char.IsWhiteSpace(after[0]) && !char.IsPunctuation(after[0])) words += " ";
        return (before + words + after, end);
    }
}
