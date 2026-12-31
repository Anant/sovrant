using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Tools;
using Sovrant.Web.Adapters;

namespace Sovrant.Web.Tests;

/// <summary>
/// An OpenAI-compatible model on a local port that follows a script: for the chat that sent <c>starter</c> it calls the
/// tools the script returns for the results so far, and answers in text when there are none. Agents get a fixed answer.
/// It is the app's provider until disposed.
/// </summary>
internal sealed class ScriptedModel : IAsyncDisposable
{
    public const string AgentAnswer = "Tea is older than coffee.";
    private const string Plan = """[{"id":"task-01","description":"Tea","dependencies":[]},{"id":"task-02","description":"Coffee","dependencies":[]}]""";

    private readonly HttpListener _listener = new();
    private readonly MutableAuthProvider _auth;
    private readonly (Uri? Url, string Key) _before;
    private readonly string _starter;
    private readonly SovrantConfig _config;
    private readonly string _model;
    private readonly Func<IReadOnlyList<string>, JsonObject[]> _script;
    private readonly Task _serving;

    public ScriptedModel(MutableAuthProvider auth, SovrantConfig config, string starter, Func<IReadOnlyList<string>, JsonObject[]> script)
    {
        (_auth, _starter, _script) = (auth, starter, script);
        _before = (auth.BaseUrl, auth.ApiKey);
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            auth.BaseUrl = new Uri($"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/v1/");
        }
        auth.ApiKey = "scripted";
        (_config, _model) = (config, config.Model);
        config.Model = "scripted";
        _listener.Prefixes.Add(auth.BaseUrl.GetLeftPart(UriPartial.Authority) + "/");
        _listener.Start();
        _serving = Task.Run(ServeAsync);
    }

    public static JsonObject Call(string tool, object input) =>
        new() { ["name"] = tool, ["arguments"] = JsonSerializer.Serialize(input) };

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext http;
            try { http = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            _ = AnswerAsync(http);
        }
    }

    private async Task AnswerAsync(HttpListenerContext http)
    {
        var request = await JsonNode.ParseAsync(http.Request.InputStream);
        var messages = request!["messages"]!.AsArray();
        var user = messages.Last(m => (string?)m!["role"] == "user")!;
        var results = messages.Skip(messages.IndexOf(user)).Where(m => (string?)m!["role"] == "tool").Select(m => Text(m!)).ToList();
        var offered = request["tools"]?.AsArray().Select(t => (string?)t!["function"]!["name"]).ToHashSet() ?? [];

        // A tool that was not offered can't be called, exactly as with a real model: it loads the tool's group first.
        var wanted = Text(user).EndsWith(_starter, StringComparison.Ordinal)
            ? _script([.. results.Where(r => ToolGroups.LoadedLabel(r) is null)])
            : [];
        var calls = wanted.Where(c => offered.Contains((string?)c["name"])).ToArray();
        if (calls.Length == 0 && offered.Contains(ToolGroups.LoaderName)
            && wanted.Select(c => ToolGroups.Of((string)c["name"]!)).FirstOrDefault(g => g is not null) is { } group)
            calls = [Call(ToolGroups.LoaderName, new { group = group.Id })];
        var message = new JsonObject { ["role"] = "assistant" };
        if (calls.Length > 0)
            message["tool_calls"] = new JsonArray([.. calls.Select((c, i) => new JsonObject
            {
                ["index"] = i, ["id"] = $"call_{messages.Count}_{i}", ["type"] = "function", ["function"] = c,
            })]);
        else
            message["content"] = Text(user).Contains("task decomposer", StringComparison.Ordinal) ? Plan : AgentAnswer;

        var streamed = (bool?)request["stream"] == true;
        var body = new JsonObject
        {
            ["id"] = "x", ["model"] = "scripted", ["object"] = streamed ? "chat.completion.chunk" : "chat.completion",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0, [streamed ? "delta" : "message"] = message, ["finish_reason"] = calls.Length > 0 ? "tool_calls" : "stop",
            }),
            ["usage"] = new JsonObject { ["prompt_tokens"] = 1, ["completion_tokens"] = 1, ["total_tokens"] = 2 },
        }.ToJsonString();
        http.Response.ContentType = streamed ? "text/event-stream" : "application/json";
        await http.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(streamed ? $"data: {body}\n\ndata: [DONE]\n\n" : body));
        http.Response.Close();
    }

    private static string Text(JsonNode message) => message["content"] switch
    {
        JsonArray blocks => string.Join('\n', blocks.Select(b => (string?)b!["text"])),
        JsonValue text => text.GetValue<string>(),
        _ => string.Empty,
    };

    public async ValueTask DisposeAsync()
    {
        _listener.Close();
        await _serving;
        (_auth.BaseUrl, _auth.ApiKey) = _before;
        _config.Model = _model;
    }
}
