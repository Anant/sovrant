using Sovrant.Runtime.Projects;

namespace Sovrant.Runtime.Tests.Projects;

/// <summary>Phase 149 — the pure Team/Private rules.</summary>
public sealed class ProjectAccessRulesTests
{
    private const string Alex = "alex.morgan@example.com";
    private const string Sam = "sam@example.com";
    private const string Priya = "priya@example.com";

    private static Project P(ProjectVisibility v) => new()
    {
        ProjectId = "p1",
        WorkspaceId = "ws1",
        Name = "Q3 launch",
        Slug = "q3",
        Visibility = v,
    };

    private static ProjectMember M(string user, ProjectRole role) => new() { ProjectId = "p1", UserId = user, Role = role };

    [Fact]
    public void CanOpen_Team_AnyWorkspaceMember()
    {
        Assert.True(ProjectAccessRules.CanOpen(P(ProjectVisibility.Team), [], Sam, isWorkspaceMember: true, isWorkspaceAdmin: false));
    }

    [Fact]
    public void CanOpen_Team_ExplicitMembersDontRestrictIt()
    {
        // Before Phase 149 an explicit member list restricted a project; now only Private does.
        Assert.True(ProjectAccessRules.CanOpen(P(ProjectVisibility.Team), [M(Alex, ProjectRole.Lead)], Sam, true, false));
    }

    [Fact]
    public void CanOpen_NeverForSomeoneOutsideTheWorkspace()
    {
        Assert.False(ProjectAccessRules.CanOpen(P(ProjectVisibility.Team), [], Sam, isWorkspaceMember: false, isWorkspaceAdmin: false));
        Assert.False(ProjectAccessRules.CanOpen(P(ProjectVisibility.Private), [M(Sam, ProjectRole.Viewer)], Sam, isWorkspaceMember: false, isWorkspaceAdmin: true));
    }

    [Fact]
    public void CanOpen_Private_MembersAndAdminsOnly()
    {
        var members = new[] { M(Alex, ProjectRole.Lead), M(Sam, ProjectRole.Viewer) };
        var project = P(ProjectVisibility.Private);

        Assert.True(ProjectAccessRules.CanOpen(project, members, Sam, true, false));
        Assert.False(ProjectAccessRules.CanOpen(project, members, Priya, true, false));
        Assert.True(ProjectAccessRules.CanOpen(project, members, Priya, true, isWorkspaceAdmin: true));
    }

    [Fact]
    public void CheckSetVisibility_OnlyALeadCanChangeIt_AndAdminsAreNotSpecialCased()
    {
        var members = new[] { M(Alex, ProjectRole.Lead), M(Sam, ProjectRole.Contributor) };

        Assert.Null(ProjectAccessRules.CheckSetVisibility(members, Alex));
        Assert.Equal(ProjectError.NotLead, ProjectAccessRules.CheckSetVisibility(members, Sam));
        Assert.Equal(ProjectError.NotLead, ProjectAccessRules.CheckSetVisibility(members, Priya));
    }

    [Fact]
    public void CheckSetVisibility_NoLeadYet_AnAdminMustAppointOneFirst()
    {
        Assert.Equal(ProjectError.NoLead, ProjectAccessRules.CheckSetVisibility([M(Sam, ProjectRole.Contributor)], Sam));
        Assert.Equal(ProjectError.NoLead, ProjectAccessRules.CheckSetVisibility([], Alex));
    }

    [Fact]
    public void UsersWhoLoseAccess_ListsEveryoneNotKept_ExceptLeadsAndAdmins()
    {
        var members = new[] { M(Alex, ProjectRole.Lead) };

        var lose = ProjectAccessRules.UsersWhoLoseAccess([Alex, Sam, Priya, "jordan@example.com"], members, [Sam], ["jordan@example.com"]);

        Assert.Equal([Priya], lose);
    }

    [Fact]
    public void AssessMove_PrivateConversation_NeverWidens()
    {
        var from = new ProjectAudience(new HashSet<string> { Alex });
        Assert.False(ProjectAccessRules.AssessMove(from, ProjectAudience.Everyone, conversationIsPrivate: true).WidensAccess);
    }

    [Fact]
    public void AssessMove_FromEveryone_NeverWidens()
    {
        var to = new ProjectAudience(new HashSet<string> { Alex, Sam });
        Assert.False(ProjectAccessRules.AssessMove(ProjectAudience.Everyone, to, conversationIsPrivate: false).WidensAccess);
        Assert.False(ProjectAccessRules.AssessMove(ProjectAudience.Everyone, ProjectAudience.Everyone, false).WidensAccess);
    }

    [Fact]
    public void AssessMove_SharedConversation_PrivateProjectToEveryone_Widens()
    {
        var from = new ProjectAudience(new HashSet<string> { Alex, Sam });

        var impact = ProjectAccessRules.AssessMove(from, ProjectAudience.Everyone, conversationIsPrivate: false);

        Assert.True(impact.WidensAccess);
        Assert.Null(impact.NewReaders); // the whole workspace gains access
    }

    [Fact]
    public void AssessMove_BetweenPrivateProjects_WidensOnlyForPeopleNotAlreadyIn()
    {
        var from = new ProjectAudience(new HashSet<string> { Alex, Sam });

        var wider = ProjectAccessRules.AssessMove(from, new ProjectAudience(new HashSet<string> { Alex, Sam, Priya }), false);
        var narrower = ProjectAccessRules.AssessMove(from, new ProjectAudience(new HashSet<string> { Alex }), false);

        Assert.True(wider.WidensAccess);
        Assert.Equal([Priya], wider.NewReaders);
        Assert.False(narrower.WidensAccess);
    }

    [Fact]
    public void ProjectAudience_Of_TeamAndNoProject_AreEveryone()
    {
        Assert.Null(ProjectAudience.Of(null, []).Users);
        Assert.Null(ProjectAudience.Of(P(ProjectVisibility.Team), [M(Alex, ProjectRole.Lead)]).Users);
        Assert.Equal([Alex], ProjectAudience.Of(P(ProjectVisibility.Private), [M(Alex, ProjectRole.Lead)]).Users!);
    }

    [Theory]
    [InlineData(ProjectError.NotLead)]
    [InlineData(ProjectError.NoLead)]
    [InlineData(ProjectError.ConfirmationRequired)]
    public void Describe_GivesAUserFacingSentence(ProjectError error)
    {
        Assert.False(string.IsNullOrWhiteSpace(ProjectAccessRules.Describe(error)));
        Assert.Equal(ProjectAccessRules.Describe(error), new ProjectException(error).Message);
    }
}
