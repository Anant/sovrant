using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Projects;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Phase 169 - "Who can use it", as the Library screen and the Add to Library window show it.</summary>
public partial class LibraryAudienceViewModel : ViewModelBase
{
    private LibraryPlace? _place;
    private bool _loading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMe), nameof(IsProject), nameof(IsTeam), nameof(ShowsProjects))]
    private LibraryScope _scope = LibraryScope.Me;

    [ObservableProperty]
    private Project? _project;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsProjects))]
    private bool _canChange = true;

    [ObservableProperty]
    private bool _canPickTeam;

    [ObservableProperty]
    private bool _canPickProject;

    [ObservableProperty]
    private string _teamHint = string.Empty;

    public ObservableCollection<Project> Projects { get; } = [];

    /// <summary>Raised when the person picks another audience (not when <see cref="Show"/> fills it).</summary>
    public event Action<LibraryAudience>? Picked;

    public bool IsMe
    {
        get => Scope == LibraryScope.Me;
        set { if (value) Pick(LibraryScope.Me); }
    }

    public bool IsProject
    {
        get => Scope == LibraryScope.Project;
        set { if (value) Pick(LibraryScope.Project); }
    }

    public bool IsTeam
    {
        get => Scope == LibraryScope.Team;
        set { if (value) Pick(LibraryScope.Team); }
    }

    public bool ShowsProjects => IsProject && CanChange && Projects.Count > 1;

    public LibraryAudience Value => new(Scope, Scope == LibraryScope.Project ? Project?.ProjectId : null);

    public void Show(LibraryPlace place, LibraryAudience value, string? currentProjectId, bool canChange = true)
    {
        ArgumentNullException.ThrowIfNull(place);
        ArgumentNullException.ThrowIfNull(value);
        _loading = true;
        _place = place;
        Projects.Clear();
        // An item's own project is listed even when the person can't add to it, so its name shows.
        foreach (var p in place.Projects.Where(p => p.ProjectId == value.ProjectId
                     || LibraryAccess.CanAdd(place.Viewer, LibraryScope.Project, p.ProjectId)))
            Projects.Add(p);
        Scope = value.Scope;
        Project = Projects.FirstOrDefault(p => p.ProjectId == value.ProjectId)
            ?? Projects.FirstOrDefault(p => p.ProjectId == currentProjectId)
            ?? Projects.FirstOrDefault();
        CanChange = canChange;
        CanPickTeam = canChange && LibraryAccess.CanAdd(place.Viewer, LibraryScope.Team, null);
        CanPickProject = canChange && place.AddableProjects.Count > 0;
        TeamHint = $"Everyone in {place.WorkspaceName}.";
        _loading = false;
        OnPropertyChanged(nameof(ShowsProjects));
    }

    private void Pick(LibraryScope scope)
    {
        if (_loading || Scope == scope)
            return;
        Scope = scope;
        Picked?.Invoke(Value);
    }

    partial void OnProjectChanged(Project? value)
    {
        if (!_loading && Scope == LibraryScope.Project && value is not null && _place is not null)
            Picked?.Invoke(Value);
    }
}
