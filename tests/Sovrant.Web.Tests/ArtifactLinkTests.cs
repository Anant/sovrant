using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Artifacts;

namespace Sovrant.Web.Tests;

/// <summary>The links the artifact store hands out must be addresses the Web app serves.</summary>
public sealed class ArtifactLinkTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("sovrant-links-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_Saved_Files_Link_Matches_A_Served_Route()
    {
        var store = new LocalArtifactStore(NullLogger<LocalArtifactStore>.Instance, _root, "/artifacts");
        var handle = await store.CreateRunScopeAsync(new ArtifactScope { WorkspaceId = "ws-1", ProjectId = "proj-1", RunId = "run-1" });
        using var content = new MemoryStream("hello"u8.ToArray());
        await store.WriteAsync(handle, "docs/report.md", content);

        var url = await store.GetAccessUrlAsync(handle, "docs/report.md", TimeSpan.FromMinutes(5));

        var values = new RouteValueDictionary();
        var route = new TemplateMatcher(TemplateParser.Parse(Sovrant.Web.Program.ArtifactStoreRoute.TrimStart('/')), []);
        Assert.True(route.TryMatch(url!.ToString(), values), url.ToString());
        Assert.Equal("ws-1", values["workspaceId"]);
        Assert.Equal("proj-1", values["projectId"]);
        Assert.Equal("run-1", values["runId"]);
        Assert.Equal("docs/report.md", values["relPath"]);
    }
}
