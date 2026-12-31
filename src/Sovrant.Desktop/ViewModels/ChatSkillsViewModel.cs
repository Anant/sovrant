using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Skills;

namespace Sovrant.Desktop.ViewModels;

/// <summary>A skill in the chat's picker, or a chip above the message box.</summary>
public sealed partial class ChatSkillViewModel(string id, string name, string who) : ViewModelBase
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Who { get; } = who;
    public string RemoveLabel => $"Remove {Name}";

    [ObservableProperty]
    private bool _isAdded;
}

/// <summary>Phase 169 - the skills one chat carries (Web's <c>ChatSkills.razor</c>). Kept with the session, so they survive page changes.</summary>
public sealed partial class ChatSkillsViewModel(
    ISkillService skills, ILibraryService library, IBuiltInSkills builtIns, Func<string> sessionId, Func<string?> workspaceId) : ViewModelBase
{
    private const string BuiltInPrefix = "builtin:";
    private IReadOnlyList<TeamSkill> _usable = [];
    private List<string> _added = [];
    private Task _loading = Task.CompletedTask;

    public ObservableCollection<ChatSkillViewModel> Chips { get; } = [];
    public ObservableCollection<ChatSkillViewModel> Yours { get; } = [];
    public ObservableCollection<ChatSkillViewModel> BuiltIn { get; } = [];

    [ObservableProperty]
    private string _search = string.Empty;

    [ObservableProperty]
    private bool _hasAny;

    partial void OnSearchChanged(string value) => Show();

    /// <summary>Whether the message starts with one of the team's skill commands, which goes to the agent as written.</summary>
    public bool HasCommand(string text) =>
        _usable.Any(s => string.Equals(text.Split([' ', '\n'], 2)[0], s.Command, StringComparison.OrdinalIgnoreCase));

    public Task ReloadAsync() => _loading = LoadAsync();

    private async Task LoadAsync()
    {
        var session = sessionId();
        try
        {
            var chat = await library.ChatAsync(App.SovrantUserId, session, workspaceId());
            var usable = chat is null ? [] : await skills.ForChatAsync(chat);
            var added = await skills.SessionSkillsAsync(session);
            if (session != sessionId())
                return;
            _usable = usable;
            _added = [.. added];
        }
        catch (Exception ex) when (ex is SkillException or NotSupportedException or System.Data.Common.DbException)
        {
            _usable = [];
            _added = [];
        }
        Show();
    }

    /// <summary>"Use in chat" on the Skills page brings the skill with it.</summary>
    public async Task AddAsync(string id)
    {
        await _loading;
        if (_added.Contains(id) || NameOf(id) is null)
            return;
        _added.Add(id);
        await SaveAsync();
    }

    [RelayCommand]
    private async Task ToggleAsync(string id)
    {
        if (!_added.Remove(id))
            _added.Add(id);
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        Show();
        try
        {
            await skills.SetSessionSkillsAsync(sessionId(), _added);
        }
        catch (Exception ex) when (ex is SkillException or System.Data.Common.DbException)
        {
            await ReloadAsync();
        }
    }

    private bool Matches(string name) => name.Contains(Search.Trim().Replace(' ', '-'), StringComparison.OrdinalIgnoreCase);

    private string? NameOf(string id) => id.StartsWith(BuiltInPrefix, StringComparison.Ordinal)
        ? builtIns.All.FirstOrDefault(b => BuiltInPrefix + b.Name == id)?.Name
        : _usable.FirstOrDefault(s => s.SkillId == id)?.Title;

    private void Show()
    {
        Chips.Clear();
        foreach (var id in _added)
        {
            if (NameOf(id) is { } name)
                Chips.Add(new ChatSkillViewModel(id, name, string.Empty));
        }

        Yours.Clear();
        foreach (var s in _usable.Where(s => Matches(s.Name)))
        {
            var who = s.Scope switch { LibraryScope.Team => "Team", LibraryScope.Project => "Project", _ => "Just me" };
            Yours.Add(new ChatSkillViewModel(s.SkillId, s.Title, who) { IsAdded = _added.Contains(s.SkillId) });
        }

        BuiltIn.Clear();
        foreach (var b in builtIns.All.Where(b => Matches(b.Name)))
            BuiltIn.Add(new ChatSkillViewModel(BuiltInPrefix + b.Name, b.Name, string.Empty) { IsAdded = _added.Contains(BuiltInPrefix + b.Name) });

        HasAny = _usable.Count > 0 || Chips.Count > 0;
    }
}
