using Avalonia.Headless.XUnit;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>The rail's "All activity" link opens Home > Activity already narrowed to agent runs when the rail is in Agents mode.</summary>
public sealed class DesktopActivityKindTests
{
    private static HistoryViewModel Build()
    {
        var workspaces = Empty<IWorkspaceService>.Create();
        var projects = Empty<IProjectService>.Create();
        var context = new ActiveContextViewModel(workspaces, projects, Empty<IPrincipalAccessor>.Create());
        return new HistoryViewModel(Empty<ISessionStore>.Create(), projects, context, workspaces, Empty<IAuditStore>.Create());
    }

    [AvaloniaFact]
    public void ShowKind_Selects_Only_That_Chip_And_Returns_To_Page_One()
    {
        var history = Build();
        history.Paging.Page = 3;

        history.ShowKind(SessionKind.Agent);

        Assert.Equal(1, history.Paging.Page);
        var selected = Assert.Single(history.Chips, c => c.IsSelected);
        Assert.Equal(SessionKind.Agent, selected.Key);

        history.ShowKind(string.Empty);
        Assert.Equal(string.Empty, Assert.Single(history.Chips, c => c.IsSelected).Key);
    }

    [AvaloniaFact]
    public void PersonChoices_UpdateInPlace_AndLeavingEveryonesPublicResetsThem()
    {
        var history = Build();
        history.Scope = history.ScopeOptions[1];
        history.SetPeople(["jo@example.com", "sam@example.com"]);
        history.Person = history.PersonOptions.Single(o => o.Key == "sam@example.com");

        history.SetPeople(["sam@example.com"]);

        Assert.Equal(["", "sam@example.com"], history.PersonOptions.Select(o => o.Key));
        Assert.Equal("sam@example.com", history.Person.Key);

        history.Scope = history.ScopeOptions[0];
        Assert.Equal(string.Empty, history.Person.Key);
    }
}
