using Avalonia.Controls;
using Avalonia.Input;
using Sovrant.Rendering;

namespace Sovrant.Desktop.Views;

/// <summary>A diagram in a window of its own (<em>Open large</em>).</summary>
public partial class DiagramWindow : Window
{
    private const double LargestScale = 3;

    public DiagramWindow() => InitializeComponent();

    public DiagramWindow(Diagram diagram, Window owner) : this()
    {
        ArgumentNullException.ThrowIfNull(diagram);
        ArgumentNullException.ThrowIfNull(owner);
        Width = owner.Bounds.Width * 0.9;
        Height = owner.Bounds.Height * 0.9;
        Drawing.Diagram = diagram;
        // As large as fits; one too big to fit keeps its own size and scrolls.
        Room.SizeChanged += (_, e) =>
        {
            var scale = Math.Clamp(Math.Min((e.NewSize.Width - 40) / diagram.Width, (e.NewSize.Height - 40) / diagram.Height), 1, LargestScale);
            Drawing.Width = diagram.Width * scale;
            Drawing.Height = diagram.Height * scale;
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Key == Key.Escape) Close();
        base.OnKeyDown(e);
    }
}
