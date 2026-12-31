using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>
/// The top-bar workspace picker: choosing a workspace makes it the current one and it stays current, including after the
/// workspace list is reloaded (which happens after creating a project, changing members, and so on).
/// </summary>
public sealed class DesktopWorkspaceSwitchTests
{
    private static Workspace W(string id, string name, WorkspaceType type) =>
        new() { WorkspaceId = id, Name = name, Slug = name.ToLowerInvariant(), Type = type, OwnerId = "alex.morgan@example.com" };

    private static async Task SettleAsync()
    {
        for (var i = 0; i < 25; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    private static (ActiveContextViewModel Context, SidebarViewModel Sidebar) Build()
    {
        IReadOnlyList<Workspace> list = [W("ws-personal", "Personal", WorkspaceType.Personal), W("ws-team", "Platform Team", WorkspaceType.Team)];
        var workspaces = Empty<IWorkspaceService>.With(nameof(IWorkspaceService.ListForUserAsync), Task.FromResult(list));
        var sessions = Empty<ISessionStore>.With(nameof(ISessionStore.ListWithTitlesAsync), Task.FromResult<IReadOnlyList<SessionListItem>>([]));
        var projects = Empty<IProjectService>.With(nameof(IProjectService.ListVisibleAsync), Task.FromResult<IReadOnlyList<Project>>([]));
        var context = new ActiveContextViewModel(workspaces, projects, Empty<IPrincipalAccessor>.Create());
        var sidebar = new SidebarViewModel(sessions, new SovrantConfig(), context, Empty<IUserPreferenceStore>.Create(),
            Empty<IProviderProfileStore>.Create(), Empty<ICredentialStore>.Create());
        return (context, sidebar);
    }

    [AvaloniaFact]
    public async Task Picking_A_Workspace_Makes_It_Current_And_It_Survives_A_Reload()
    {
        var (context, sidebar) = Build();

        await context.RefreshCommand.ExecuteAsync(null);
        await SettleAsync();
        Assert.True(context.HasMultipleWorkspaces);
        Assert.Equal(2, context.Workspaces.Count);

        // Nothing is selected yet, so the reload picks the personal workspace.
        Assert.Equal("ws-personal", context.SelectedWorkspace?.Id);

        var team = context.Workspaces.Single(w => w.Id == "ws-team");
        sidebar.PickWorkspaceCommand.Execute(team);
        await SettleAsync();
        Assert.Equal("ws-team", context.ActiveWorkspaceId);
        Assert.Equal("Platform Team", context.ActiveWorkspaceName);
        Assert.Equal("ws-team", context.SelectedWorkspace?.Id);

        await context.RefreshCommand.ExecuteAsync(null);
        await SettleAsync();
        Assert.Equal("ws-team", context.ActiveWorkspaceId);
        Assert.Equal("ws-team", context.SelectedWorkspace?.Id);
        Assert.True(context.Workspaces.Single(w => w.Id == "ws-team").IsCurrent);
    }

    [AvaloniaFact]
    public async Task The_Top_Bar_Picker_Row_Is_Wired_To_The_Pick_Command()
    {
        var (context, sidebar) = Build();
        await context.RefreshCommand.ExecuteAsync(null);
        await SettleAsync();

        var bar = new TopContextBarView { DataContext = sidebar };
        var window = new Window { Width = 900, Height = 300, Content = bar };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var picker = bar.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "WorkspacePicker");
            Assert.True(picker.IsVisible);
            picker.Flyout!.ShowAt(picker);
            Dispatcher.UIThread.RunJobs();

            var content = (Control)((Flyout)picker.Flyout).Content!;
            var rows = content.GetLogicalDescendants().OfType<Button>().ToList();
            var team = rows.Single(b => b.CommandParameter is WorkspaceOption { Id: "ws-team" });
            Assert.NotNull(team.Command);

            // Click it the way a person does (the row's Click handler closes the popover, then the command runs).
            var at = team.TranslatePoint(new Avalonia.Point(team.Bounds.Width / 2, team.Bounds.Height / 2), window)!.Value;
            window.MouseMove(at);
            window.MouseDown(at, Avalonia.Input.MouseButton.Left);
            window.MouseUp(at, Avalonia.Input.MouseButton.Left);
            await SettleAsync();
            Assert.Equal("ws-team", context.ActiveWorkspaceId);
            Assert.Equal("ws-team", context.SelectedWorkspace?.Id);
        }
        finally
        {
            window.Close();
        }
    }
}
