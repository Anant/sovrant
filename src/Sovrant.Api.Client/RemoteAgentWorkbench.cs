using System.Net.Http.Json;
using System.Text.Json;
using Sovrant.Agents.Shared;
using Sovrant.Agents.Templates;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;

namespace Sovrant.Client.Remote;

/// <summary>
/// <see cref="IAgentWorkbench"/> backed by the Sovrant server's <c>/v1/agents</c> and <c>/v1/runs</c>. A run happens
/// on the server; what it asks is put to the person here.
/// </summary>
internal sealed class RemoteAgentWorkbench(IHttpClientFactory httpClientFactory, IToolConfirmationHandler person) : IAgentWorkbench
{
    private static readonly JsonSerializerOptions s_json = AgentWorkbenchJson.Options;
    private readonly HttpClient _http = httpClientFactory.CreateClient("SovrantApi");

    private static Uri Route(string path) => new(path, UriKind.Relative);

    public async Task<IReadOnlyList<AgentTemplate>> ListAsync(CancellationToken ct = default) =>
        (await _http.GetFromJsonAsync<AgentList>(Route("/v1/agents"), s_json, ct))?.Agents ?? [];

    public async Task SaveAsync(AgentTemplate template, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        var exists = (await ListAsync(ct)).Any(a => string.Equals(a.Name, template.Name, StringComparison.OrdinalIgnoreCase));
        using var content = JsonContent.Create(template, options: s_json);
        using var response = exists
            ? await _http.PutAsync(Route(ServerApi.Path($"/v1/agents/{template.Name}")), content, ct)
            : await _http.PostAsync(Route("/v1/agents"), content, ct);
        await EnsureAsync(response, ct);
    }

    public async Task DeleteAsync(string name, CancellationToken ct = default)
    {
        using var response = await _http.DeleteAsync(Route(ServerApi.Path($"/v1/agents/{name}")), ct);
        await EnsureAsync(response, ct);
    }

    // The server runs it as whoever is signed in, in their workspace.
    public async Task<AdHocAgentRunResult> RunAsync(
        string name, string prompt, string workspaceId, string? projectId, string userId, string? folderId = null,
        IToolConfirmationHandler? asks = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route(ServerApi.Path($"/v1/agents/{name}/runs")));
        request.Content = JsonContent.Create(new { prompt, project_id = projectId, folder_id = folderId, ask = true });
        if (!string.IsNullOrEmpty(workspaceId))
            request.Headers.Add("X-Workspace-Id", workspaceId);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (ServerApi.IsRefusal(response))
            return new(string.Empty, false, string.Empty, (await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();

        // Cancelled when the run ends for any reason, so no card stays open for a run that is over.
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
        List<Task> answers = [];
        var runId = string.Empty;
        try
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data: {", StringComparison.Ordinal))
                    continue;

                using var chunk = JsonDocument.Parse(line["data: ".Length..]);
                if (!chunk.RootElement.TryGetProperty("sovrant", out var happened))
                    continue;

                var what = happened.GetProperty("event").GetString();
                if (what == "run_started")
                {
                    runId = happened.GetProperty("run_id").GetString() ?? string.Empty;
                }
                else if (what == "ask" && happened.GetProperty("ask").Deserialize<ApprovalQuestion>() is { } question)
                {
                    answers.Add(AnswerAsync(asks ?? person, runId, question, run.Token));
                }
                else if (what == "run_finished")
                {
                    var output = chunk.RootElement.GetProperty("choices")[0].GetProperty("delta").GetProperty("content").GetString();
                    var error = happened.TryGetProperty("error", out var said) ? said.GetString() : null;
                    return new(runId, error is null, output ?? string.Empty, error);
                }
            }

            return new(runId, false, string.Empty, "The server stopped answering before the run ended.");
        }
        finally
        {
            await run.CancelAsync();
            await Task.WhenAll(answers);
        }
    }

    public async Task<IReadOnlyList<AgentRunRecord>> RunsAsync(AgentRunFilter? filter = null, int limit = 50, CancellationToken ct = default)
    {
        var query = new List<string> { $"limit={limit}" };
        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
                query.Add($"{name}={Uri.EscapeDataString(value)}");
        }

        Add("workspaceId", filter?.WorkspaceId);
        Add("projectId", filter?.ProjectId);
        Add("memberId", filter?.MemberId);
        Add("kind", filter?.Kind);
        Add("status", filter?.Status);
        return (await _http.GetFromJsonAsync<RunList>(Route("/v1/runs?" + string.Join('&', query)), s_json, ct))?.Runs ?? [];
    }

    // The server takes the owner from the sign-in and writes its own audit entry.
    public async Task SetRunPrivacyAsync(string runId, string userId, bool isPrivate, CancellationToken ct = default)
    {
        using var content = JsonContent.Create(new { isPrivate });
        using var response = await _http.PatchAsync(Route(ServerApi.Path($"/v1/agent-runs/{runId}/privacy")), content, ct);
        await EnsureAsync(response, ct);
    }

    private async Task AnswerAsync(IToolConfirmationHandler who, string runId, ApprovalQuestion question, CancellationToken ct)
    {
        try
        {
            var answer = await who.AnswerAsync(question, ct);
            using var content = JsonContent.Create(answer);
            using var response = await _http.PostAsync(Route(ServerApi.Path($"/v1/sessions/{runId}/asks/{question.QuestionId}")), content, ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or HttpRequestException)
        {
            // The run ended or the connection closed; the server refuses what was still open.
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (ServerApi.IsRefusal(response))
            throw new InvalidOperationException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
    }

    private sealed record AgentList(IReadOnlyList<AgentTemplate> Agents);

    private sealed record RunList(IReadOnlyList<AgentRunRecord> Runs);
}
