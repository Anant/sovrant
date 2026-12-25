using System.Net;
using System.Text.Json.Nodes;
using Sovrant.Runtime.Mcp.Views;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 102 — the page Desktop's web view shows: Sovrant's own, holding the integration's view in a sandboxed frame.
/// The view's rules are written on both, so the frame can't be moved to another address either.
/// </summary>
public static class ViewHostPage
{
    public static string Build(ViewDocument document, IntegrationView view, bool dark)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(view);

        // A rule written inside a page can't sandbox it; the frame's own attribute does that.
        var rules = string.Join("; ", IntegrationViews.Policy(document).Split("; ")
            .Where(r => !r.StartsWith("sandbox", StringComparison.Ordinal) && !r.StartsWith("frame-ancestors", StringComparison.Ordinal)));
        var meta = $"<!doctype html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"{rules}\">";

        return meta +
            "<style>html,body{margin:0;height:100%;overflow:hidden}iframe{border:0;width:100%;height:100%!important;background:#fff}</style>" +
            "<iframe id=\"view\" sandbox=\"allow-scripts\" referrerpolicy=\"no-referrer\"></iframe>" +
            "<script>" + Bridge() + "</script>" +
            "<script>(function(){var f=document.getElementById('view');" +
            $"window.sovrantViews.attach(f,{Quoted(view.InputJson)},{Quoted(view.ResultJson)},'desktop','{(dark ? "dark" : "light")}');" +
            $"f.srcdoc={Quoted(meta + document.Html)};}})();</script>";
    }

    // The default encoder escapes "<", so nothing from the integration can close the script it sits in.
    private static string Quoted(string text) => JsonValue.Create(text)!.ToJsonString();

    private static string Bridge()
    {
        using var stream = typeof(ViewHostPage).Assembly.GetManifestResourceStream("view-bridge.js")
            ?? throw new InvalidOperationException("The view bridge is missing from this build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
