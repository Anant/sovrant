using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Tools;

namespace Sovrant.Desktop.ViewModels;

/// <summary>The open chat's choices for groups of tools, shown in the composer's Tools menu.</summary>
public partial class ActiveContextViewModel
{
    public IReadOnlyList<ToolGroupRow> ToolGroupRows => _toolGroupRows ??=
        [.. ToolGroups.All.Select(g => new ToolGroupRow(g, () => ToolGroupsChosen?.Invoke()))];

    private IReadOnlyList<ToolGroupRow>? _toolGroupRows;

    /// <summary>Raised when the person changes a choice, not when a chat is opened.</summary>
    public event Action? ToolGroupsChosen;

    /// <summary>The choices that aren't Auto.</summary>
    public IReadOnlyDictionary<string, ToolGroupMode> ToolGroupModes =>
        ToolGroupRows.Where(r => r.Mode != ToolGroupMode.Auto).ToDictionary(r => r.Id, r => r.Mode, StringComparer.Ordinal);

    /// <summary>Shows a chat's saved choices.</summary>
    public void ShowToolGroups(IReadOnlyDictionary<string, ToolGroupMode> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        foreach (var row in ToolGroupRows)
            row.Mode = modes.GetValueOrDefault(row.Id);
    }

    /// <summary>Turns a group on for the open chat, as the person asked.</summary>
    public void TurnOnToolGroup(string id)
    {
        if (ToolGroupRows.FirstOrDefault(r => r.Id == id) is { } row)
            row.ChooseCommand.Execute(nameof(ToolGroupMode.On));
    }
}

/// <summary>One group's row in the Tools menu.</summary>
public sealed partial class ToolGroupRow(ToolGroup group, Action chosen) : ObservableObject
{
    public string Id => group.Id;
    public string Name => group.Name;
    public string Summary => group.Summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAuto), nameof(IsOn), nameof(IsOff))]
    private ToolGroupMode _mode;

    public bool IsAuto => Mode == ToolGroupMode.Auto;
    public bool IsOn => Mode == ToolGroupMode.On;
    public bool IsOff => Mode == ToolGroupMode.Off;

    [RelayCommand]
    private void Choose(string mode)
    {
        Mode = Enum.Parse<ToolGroupMode>(mode);
        chosen();
    }
}
