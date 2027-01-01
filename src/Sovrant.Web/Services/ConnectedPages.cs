namespace Sovrant.Web.Services;

/// <summary>
/// The pages that work while this app is connected to a server. The rest still read this app's own database,
/// which would look like the server's data, so they are not shown (Phase 146 brings them over).
/// </summary>
internal static class ConnectedPages
{
    private static readonly string[] s_pages = ["/", "/chat", "/projects", "/settings", "/help", "/admin", "/admin/providers", "/admin/workspaces", "/workspaces", "/governance", "/artifacts", "/agents", "/workflows", "/orchestration", "/library", "/skills", "/memory"];

    /// <summary>Whether <paramref name="path"/> (with or without a query) can be shown.</summary>
    internal static bool Works(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var page = path.Split('?', '#')[0];
        return s_pages.Any(p => page.Equals(p, StringComparison.OrdinalIgnoreCase))
            || page.StartsWith("/projects/", StringComparison.OrdinalIgnoreCase);
    }
}
