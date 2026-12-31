using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Rendering;

namespace Sovrant.Desktop.ViewModels;

/// <summary>A <c>mermaid</c> block in a reply: the drawing, or its source and why it can't be drawn (Phase 152).</summary>
public sealed partial class DiagramCardViewModel(string source) : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDrawing), nameof(SourceText))]
    private bool _showsSource;

    public string Source { get; } = source;

    public Diagram Diagram { get; } = DiagramDrawer.Draw(source);

    public bool IsDrawn => Diagram.Problem is null;

    public bool ShowsDrawing => IsDrawn && !ShowsSource;

    /// <summary>What the first button says.</summary>
    public string SourceText => ShowsSource ? DiagramCardText.ShowDiagram : DiagramCardText.ShowSource;

    [RelayCommand]
    private void ToggleSource() => ShowsSource = !ShowsSource;
}
