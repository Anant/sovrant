using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Projects;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 149 - every project the person can open in the active workspace, with a way back to archived ones. Projects
/// live in the sidebar and on their own page; this list is where "All projects" leads. Admins see every project.
/// </summary>
public partial class ProjectsViewModel : ViewModelBase
{
    private readonly IProjectService _projectService;
    private readonly ActiveContextViewModel _activeContext;
    private readonly IPrincipalAccessor _principal;
    private readonly List<ProjectItemViewModel> _all = [];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private string _subtitle = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _showArchived;

    public ObservableCollection<ProjectItemViewModel> FilteredProjects { get; } = [];
    public bool HasProjects => FilteredProjects.Count > 0;
    public string EmptyText => _all.Count == 0
        ? "No projects yet. Create your first project to keep a piece of work's conversations, files and notes together."
        : ShowArchived ? "No archived projects." : "No projects match.";

    public ProjectsViewModel(IProjectService projectService, ActiveContextViewModel activeContext, IPrincipalAccessor principal)
    {
        _projectService = projectService;
        _activeContext = activeContext;
        _principal = principal;
        _activeContext.ContextChanged += () => _ = LoadAsync();
        _ = LoadAsync();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnShowArchivedChanged(bool value) => ApplyFilter();

    [RelayCommand] private Task RefreshAsync() => LoadAsync();
    [RelayCommand] private void ShowActive() => ShowArchived = false;
    [RelayCommand] private void ShowArchivedList() => ShowArchived = true;

    [RelayCommand]
    private static void NewProject()
    {
        if (App.Services?.GetService(typeof(SidebarViewModel)) is SidebarViewModel sidebar)
            sidebar.NewProjectCommand.Execute(null);
    }

    [RelayCommand]
    private static void OpenProject(ProjectItemViewModel project)
    {
        if (App.Services?.GetService(typeof(SidebarViewModel)) is SidebarViewModel sidebar)
            sidebar.OpenProject(project.Id);
    }

    private async Task LoadAsync()
    {
        var workspaceId = _activeContext.ActiveWorkspaceId;
        if (string.IsNullOrEmpty(workspaceId)) return;
        try
        {
            await App.RuntimeReady.Task.ConfigureAwait(false);
            var projects = _principal.IsAdmin
                ? await _projectService.ListAsync(workspaceId, includeArchived: true).ConfigureAwait(false)
                : await _projectService.ListVisibleAsync(workspaceId, App.SovrantUserId, includeArchived: true).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _all.Clear();
                foreach (var p in projects)
                    _all.Add(new ProjectItemViewModel
                    {
                        Id = p.ProjectId, Name = p.Name, Description = p.Description ?? string.Empty, CreatedAt = p.CreatedAt,
                        IsArchived = p.ArchivedAt.HasValue, IsPrivate = p.Visibility == ProjectVisibility.Private,
                    });
                Subtitle = $"{_all.Count(p => !p.IsArchived)} in {_activeContext.ActiveWorkspaceName}";
                ApplyFilter();
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = $"Failed to load projects: {ex.Message}";
        }
    }

    private void ApplyFilter()
    {
        FilteredProjects.Clear();
        var q = SearchText.Trim();
        foreach (var p in _all.Where(p => p.IsArchived == ShowArchived)
                     .Where(p => q.Length == 0 || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            FilteredProjects.Add(p);
        OnPropertyChanged(nameof(HasProjects));
        OnPropertyChanged(nameof(EmptyText));
    }
}

public partial class ProjectItemViewModel : ViewModelBase
{
    [ObservableProperty] private string _id = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private DateTimeOffset _createdAt;
    [ObservableProperty] private bool _isArchived;
    [ObservableProperty] private bool _isPrivate;
    public string VisibilityLabel => IsPrivate ? "Private" : "Team";
}
