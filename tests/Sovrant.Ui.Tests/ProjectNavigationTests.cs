using Sovrant.Web.Components.Shared;
using Sovrant.Web.Services;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 149 — Web navigation: the Chat | Agents mode, which groups the expanded rail lists, and the New project slug.</summary>
public sealed class ProjectNavigationTests
{
    [Theory]
    [InlineData("/agents", SidebarMode.Agents)]
    [InlineData("/orchestration", SidebarMode.Agents)]
    [InlineData("/workflows", SidebarMode.Agents)]
    [InlineData("/", SidebarMode.Chat)]
    [InlineData("/chat", SidebarMode.Chat)]
    [InlineData("/projects", SidebarMode.Chat)]
    public void ModeFor_AgentPagesShowAgents_ChatAndProjectPagesShowChat(string path, SidebarMode expected)
    {
        // Whatever was chosen before doesn't matter on these pages.
        Assert.Equal(expected, AppNavModel.ModeFor(path, SidebarMode.Chat));
        Assert.Equal(expected, AppNavModel.ModeFor(path, SidebarMode.Agents));
    }

    [Theory]
    [InlineData("/dashboard")]
    [InlineData("/skills")]
    [InlineData("/admin/providers")]
    public void ModeFor_OtherPages_KeepWhatThePersonLastChose(string path)
    {
        Assert.Equal(SidebarMode.Agents, AppNavModel.ModeFor(path, SidebarMode.Agents));
        Assert.Equal(SidebarMode.Chat, AppNavModel.ModeFor(path, SidebarMode.Chat));
    }

    [Fact]
    public void ExpandedRail_ListsOnlyHomeKnowledgeArtifactsHelpAndAdmin_ProjectsIsNotANavGroup()
    {
        Assert.Equal(["dashboard", "knowledge", "artifacts", "help", "admin"], AppNavModel.ExpandedGroupKeys);
        Assert.All(AppNavModel.ExpandedGroupKeys, k => Assert.Contains(AppNavModel.Groups, g => g.Key == k));
    }

    [Fact]
    public void CollapsedRail_KeepsAnIconForEveryGroup_IncludingProjects()
    {
        Assert.Equal(["dashboard", "chat", "projects", "agents", "knowledge", "artifacts", "help", "admin"], AppNavModel.Groups.Select(g => g.Key));
        Assert.Equal("projects", AppNavModel.GroupForPath("/projects")?.Key);
    }

    [Theory]
    [InlineData("Q4 planning", "q4-planning")]
    [InlineData("  Billing   migration!! ", "billing-migration")]
    [InlineData("###", "project")]
    [InlineData("Ünïcode name", "n-code-name")]
    public void Slugify_ProducesASafeSlug(string name, string expected) =>
        Assert.Equal(expected, ProjectCreateDialog.Slugify(name));

    [Fact]
    public void Slugify_CapsTheLength()
    {
        var slug = ProjectCreateDialog.Slugify(new string('a', 200));

        Assert.Equal(60, slug.Length);
        Assert.Matches("^[a-z0-9-]+$", slug);
    }
}
