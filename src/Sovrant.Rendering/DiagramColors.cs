namespace Sovrant.Rendering;

/// <summary>The colours of a drawing, from the apps' own light and dark themes.</summary>
internal sealed record DiagramColors(
    string Background, string Text, string Accent, string Border, string Surface, string Line,
    string Running, string Done, string Failed)
{
    public static DiagramColors Light { get; } = new(
        "#FFFFFF", "#1A1A1A", "#6D52C6", "#C4C4C4", "#F6F6F6", "#777777", "#6D52C6", "#4CAF50", "#F44336");

    public static DiagramColors Dark { get; } = new(
        "#2A2A2A", "#F0F0F0", "#A996F0", "#5A5A5A", "#333333", "#8A8A8A", "#A996F0", "#4CAF50", "#F44336");
}
