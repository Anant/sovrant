using Sovrant.Runtime.Session;
using Sovrant.Web.Services;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 154: runs started from a library page are filed in the current project and folder, so Web must remember the folder.</summary>
public sealed class WebActiveFolderTests
{
    private static ActiveContextService Context() => new();

    [Fact]
    public void SettingAFolder_IsRemembered_AndRaisesOnChanged()
    {
        var ctx = Context();
        var raised = 0;
        ctx.OnChanged += () => raised++;

        ctx.SetFolder("f-1");

        Assert.Equal("f-1", ctx.FolderId);
        Assert.Equal(1, raised);
        ctx.SetFolder("f-1");
        Assert.Equal(1, raised); // no change, no event
    }

    [Fact]
    public void ChangingProjectScopeOrWorkspace_ClearsTheFolder()
    {
        var ctx = Context();
        ctx.SetFolder("f-1");
        ctx.SetProject("p-2", "Other");
        Assert.Null(ctx.FolderId);

        ctx.SetFolder("f-2");
        ctx.SetScope(SidebarScope.Of("p-3"), "Third");
        Assert.Null(ctx.FolderId);

        ctx.SetFolder("f-3");
        ctx.SetWorkspace("ws-2", "Second");
        Assert.Null(ctx.FolderId);
    }

    [Fact]
    public void EmptyFolder_MeansNone()
    {
        var ctx = Context();
        ctx.SetFolder("f-1");
        ctx.SetFolder("");
        Assert.Null(ctx.FolderId);
    }
}
