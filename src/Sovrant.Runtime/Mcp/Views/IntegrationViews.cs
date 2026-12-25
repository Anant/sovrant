using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;

namespace Sovrant.Runtime.Mcp.Views;

/// <summary>
/// Phase 102 — which tools offer a view, and fetching one. Everything an integration sends is untrusted: the page is
/// only ever shown in a closed box, under <see cref="Policy"/>.
/// </summary>
public sealed partial class IntegrationViews(McpClientRegistry clients)
{
    /// <summary>The MCP extension that says a client can show views.</summary>
    public const string ExtensionId = "io.modelcontextprotocol/ui";

    public const string MimeType = "text/html;profile=mcp-app";

    private const int MaxHtml = 2_000_000;
    private const int MaxDomains = 16;

    private readonly ConcurrentDictionary<string, (string Server, string Uri)> _tools = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Server, string Tool), bool> _forViews = new();
    private static readonly AsyncLocal<Capture?> s_capture = new();

    [GeneratedRegex(@"^(https|wss)://(\*\.)?[a-z0-9-]+(\.[a-z0-9-]+)+(:\d{1,5})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Domain();

    /// <summary>The Governance choice as it is saved; anything unknown asks first.</summary>
    public static IntegrationViewMode ModeFrom(string? saved) => saved switch
    {
        "off" => IntegrationViewMode.Off,
        "always" => IntegrationViewMode.Always,
        _ => IntegrationViewMode.Ask,
    };

    /// <summary>Records what a tool's description says about its view. False when the model must not be offered the tool.</summary>
    public bool Note(string server, string toolName, JsonObject? meta)
    {
        _tools.TryRemove(toolName, out _);
        var ui = meta?["ui"] as JsonObject;
        var uri = Text(ui?["resourceUri"]) ?? Text(meta?["ui/resourceUri"]);
        if (uri?.StartsWith("ui://", StringComparison.Ordinal) == true) _tools[toolName] = (server, uri);
        var who = ui?["visibility"] as JsonArray;
        if (who is null || who.Any(w => Text(w) == "app")) _forViews[(server, toolName)] = true;
        else _forViews.TryRemove((server, toolName), out _);
        return who is null || who.Any(w => Text(w) == "model");
    }

    /// <summary>Whether a view from this integration may ask for this tool: one of its own, not meant for the model alone.</summary>
    public bool ViewMayCall(string server, string toolName) => _forViews.ContainsKey((server, toolName));

    /// <summary>Drops what is known about a server's tools, before they are read again.</summary>
    public void Forget(string server)
    {
        foreach (var (tool, view) in _tools)
        {
            if (view.Server == server) _tools.TryRemove(tool, out _);
        }
        foreach (var key in _forViews.Keys.Where(k => k.Server == server))
            _forViews.TryRemove(key, out _);
    }

    /// <summary>Starts listening, on this async flow, for the view of the tool call about to run.</summary>
    public static Capture Listen() => s_capture.Value = new Capture();

    /// <summary>Called by a tool's handler with what the integration answered.</summary>
    public void Answered(string toolName, IReadOnlyDictionary<string, object?> arguments, CallToolResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (s_capture.Value is not { } capture || result.IsError == true || !_tools.TryGetValue(toolName, out var view)) return;
        capture.View = new IntegrationView(view.Server, toolName, view.Uri,
            JsonSerializer.Serialize(arguments),
            JsonSerializer.Serialize(result, ModelContextProtocol.McpJsonUtilities.DefaultOptions));
    }

    /// <summary>Fetches a view's page; null when the integration is gone or sends something else.</summary>
    public async Task<ViewDocument?> LoadAsync(IntegrationView view, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (!clients.Clients.TryGetValue(view.Server, out var client)) return null;
        var read = await client.ReadResourceAsync(new Uri(view.Address), cancellationToken: ct).ConfigureAwait(false);
        return read.Contents.OfType<TextResourceContents>().FirstOrDefault() is { } page ? Read(page) : null;
    }

    /// <summary>The page in a resource, or null when it isn't a view.</summary>
    public static ViewDocument? Read(TextResourceContents page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.MimeType?.Replace(" ", string.Empty, StringComparison.Ordinal) != MimeType
            || page.Text is not { Length: > 0 and <= MaxHtml } html)
        {
            return null;
        }

        var csp = (page.Meta?["ui"] as JsonObject)?["csp"] as JsonObject;
        return new ViewDocument(html, Domains(csp?["connectDomains"]), Domains(csp?["resourceDomains"]));
    }

    /// <summary>
    /// The rules the page is served under. <c>sandbox</c> gives it an origin of its own even if it is opened directly,
    /// so it can reach nothing of Sovrant's, and it may only load from the addresses the integration declared.
    /// </summary>
    public static string Policy(ViewDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var load = string.Concat(document.ResourceDomains.Select(d => " " + d));
        var connect = document.ConnectDomains.Count == 0 ? " 'none'" : string.Concat(document.ConnectDomains.Select(d => " " + d));
        return "sandbox allow-scripts; default-src 'none'; " +
            $"script-src 'unsafe-inline'{load}; style-src 'unsafe-inline'{load}; img-src data:{load}; " +
            $"font-src data:{load}; media-src data:{load}; connect-src{connect}; " +
            "frame-src 'none'; object-src 'none'; form-action 'none'; base-uri 'none'; frame-ancestors 'self'";
    }

    // Only plain host names: anything else could add rules of its own to the policy.
    private static string[] Domains(JsonNode? list) =>
        list is JsonArray items
            ? [.. items.Select(Text).OfType<string>().Where(d => Domain().IsMatch(d)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxDomains)]
            : [];

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Where a tool call's view is left for whoever ran it.</summary>
    public sealed class Capture
    {
        public IntegrationView? View { get; internal set; }
    }
}
