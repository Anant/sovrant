using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Client.Remote;
using Sovrant.Commands;
using Sovrant.Desktop;
using Sovrant.Desktop.Adapters;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Sovrant.Web.Services;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>What Web and Desktop do while connected to a server (Phase 161).</summary>
public sealed class ConnectedToServerTests
{
    [Fact]
    public async Task Desktop_UsesTheServersDataAndItsOwnPrompts()
    {
        var handler = new DesktopConfirmationHandler();
        await using var services = new ServiceCollection().AddLogging()
            .AddEmbeddedRuntime(new SovrantConfig(), new BootstrapConfig(), handler)
            .ConnectToServer(new SovrantRemoteOptions { Url = "http://127.0.0.1:1" })
            .BuildServiceProvider();

        Assert.IsType<RemoteFolderService>(services.GetRequiredService<IFolderService>());
        Assert.IsType<RemoteRememberedApprovalService>(services.GetRequiredService<IRememberedApprovalService>());
        Assert.IsType<RemoteRuntimeSessionPool>(services.GetRequiredService<IRuntimeSessionPool>());
        Assert.IsType<RemoteSessionStore>(services.GetRequiredService<ISessionStore>());
        Assert.Equal("RemoteProjectService", services.GetRequiredService<IProjectService>().GetType().Name);
        Assert.Equal("RemoteWorkspaceService", services.GetRequiredService<IWorkspaceService>().GetType().Name);
        Assert.Same(handler, services.GetRequiredService<IToolConfirmationHandler>());
        // The app used to end at startup because this one was missing.
        Assert.NotNull(services.GetRequiredService<Sovrant.Runtime.Auth.ITokenService>());
        Assert.NotNull(services.GetRequiredService<RemoteToolRegistry>());
    }

    [Theory]
    [InlineData("Chat", "/", true)]
    [InlineData("Projects", "/projects", true)]
    [InlineData("Project:p1", "/projects/p1?tab=settings", true)]
    [InlineData("Settings", "/settings", true)]
    [InlineData("Help", "/help", true)]
    [InlineData("Dashboard", "/dashboard", false)]
    [InlineData("Memory", "/memory", false)]
    [InlineData("AdminProviders", "/admin/providers", true)]
    [InlineData("AdminWorkspaces", "/admin/workspaces", true)]
    [InlineData("Workspaces", "/workspaces", true)]
    [InlineData("Governance", "/governance", true)]
    [InlineData("Diagnostics", "/diagnostics", false)]
    public void PagesThatWouldShowThisAppsData_AreNotShown(string desktopPage, string webPath, bool works)
    {
        Assert.Equal(works, MainViewModel.WorksWhileConnected(desktopPage));
        Assert.Equal(works, ConnectedPages.Works(webPath));
    }

    // Web only, so far: these read the server. Desktop has no connected screen for them yet.
    [Theory]
    [InlineData("Artifacts", "/artifacts")]
    public void ScreensOfTheServer_AreShownInWebOnly(string desktopPage, string webPath)
    {
        Assert.False(MainViewModel.WorksWhileConnected(desktopPage));
        Assert.True(ConnectedPages.Works(webPath));
    }

    [Theory]
    [InlineData("clear", true)]
    [InlineData("HELP", true)]
    [InlineData("model", false)]
    [InlineData("memory", false)]
    public void Commands_ThatWouldUseThisAppsData_AreRefused(string command, bool allowed) =>
        Assert.Equal(allowed, new ConnectedAppCommandPolicy().GetBlockReason(command) is null);

    [Fact]
    public async Task Web_SaysWhenTheServerDoesNotAnswer()
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        using var body = new MemoryStream();
        context.Response.Body = body;

        await ServerUnreachable.HandleAsync(context, _ => throw new HttpRequestException("Connection refused"));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, context.Response.StatusCode);
        Assert.Contains("Can't reach the server", System.Text.Encoding.UTF8.GetString(body.ToArray()), StringComparison.Ordinal);
    }
}
