using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Commands;

namespace Sovrant.Desktop.ViewModels;

public partial class CommandPaletteViewModel : ViewModelBase
{
    private readonly IReadOnlyList<ISlashCommand> _allCommands;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private CommandItem? _selectedItem;

    public ObservableCollection<CommandItem> FilteredCommands { get; } = [];

    /// <summary>Phase 149 - projects, conversations and actions matching the search ("Go to").</summary>
    public ObservableCollection<PaletteTarget> Targets { get; } = [];

    /// <summary>Supplies the targets for a query; set by the main view model.</summary>
    public Func<string, IReadOnlyList<PaletteTarget>>? TargetProvider { get; set; }

    /// <summary>Raised when a project, conversation or action is chosen.</summary>
    public event EventHandler<PaletteTarget>? TargetChosen;

    public bool HasTargets => Targets.Count > 0;

    [RelayCommand]
    private void ChooseTarget(PaletteTarget? target)
    {
        if (target is null) return;
        IsOpen = false;
        TargetChosen?.Invoke(this, target);
    }

    public event EventHandler<SlashCommandResult>? CommandExecuted;

    public CommandPaletteViewModel(IEnumerable<ISlashCommand> commands)
    {
        _allCommands = commands.OrderBy(c => c.Category).ThenBy(c => c.Name).ToList();
        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [RelayCommand]
    private void Toggle()
    {
        IsOpen = !IsOpen;
        if (IsOpen)
        {
            SearchText = string.Empty;
            // Re-read the targets every time it opens: an unchanged empty query would otherwise keep the list
            // built at startup, before any conversations or projects had loaded.
            ApplyFilter();
        }
    }

    [RelayCommand]
    private async Task ExecuteAsync(CommandItem? item)
    {
        if (item is null) return;
        IsOpen = false;

        var cmd = _allCommands.FirstOrDefault(c =>
            c.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
        if (cmd is null) return;

        var result = await cmd.ExecuteAsync(string.Empty);
        CommandExecuted?.Invoke(this, result);
    }

    private void ApplyFilter()
    {
        FilteredCommands.Clear();
        var query = SearchText.Trim();
        Targets.Clear();
        foreach (var target in TargetProvider?.Invoke(query) ?? [])
            Targets.Add(target);
        OnPropertyChanged(nameof(HasTargets));

        foreach (var cmd in _allCommands)
        {
            if (query.Length > 0
                && !cmd.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !cmd.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !cmd.Category.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FilteredCommands.Add(new CommandItem
            {
                Name = cmd.Name,
                Description = cmd.Description,
                Category = cmd.Category,
            });
        }
    }
}

public partial class CommandItem : ViewModelBase
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _category = string.Empty;
}

/// <summary>Phase 149 - one "Go to" entry in the palette: a project, a conversation, or an action such as New project.</summary>
public sealed record PaletteTarget(string Kind, string Id, string Title, string Detail);
