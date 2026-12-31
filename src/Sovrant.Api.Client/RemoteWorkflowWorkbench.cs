using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Engine;
using Sovrant.Runtime.Workflows;

namespace Sovrant.Client.Remote;

/// <summary><see cref="IWorkflowWorkbench"/> backed by the Sovrant server's <c>/v1/workflows</c>.</summary>
internal sealed class RemoteWorkflowWorkbench(IHttpClientFactory httpClientFactory) : IWorkflowWorkbench
{
    private static readonly JsonSerializerOptions s_json = new()
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http = httpClientFactory.CreateClient("SovrantApi");

    private static Uri Route(string path) => new(path, UriKind.Relative);

    // Path escapes what is put into it, so what follows the id is added afterwards.
    private static Uri Of(string id, string rest) => Route(ServerApi.Path($"/v1/workflows/{id}") + rest);

    // The server limits anyone but an admin to their own.
    public async Task<IReadOnlyList<Workflow>> ListAsync(string? ownerUserId, int limit, CancellationToken ct = default)
    {
        var query = $"/v1/workflows?limit={limit}" + (ownerUserId is null ? string.Empty : $"&ownerUserId={Uri.EscapeDataString(ownerUserId)}");
        return (await _http.GetFromJsonAsync<WorkflowList>(Route(query), s_json, ct))?.Workflows ?? [];
    }

    public async Task<IReadOnlyList<WorkflowEvent>> EventsAsync(string id, CancellationToken ct = default) =>
        (await _http.GetFromJsonAsync<EventList>(Of(id, "/events"), s_json, ct))?.Events ?? [];

    public async Task<IReadOnlyDictionary<int, WorkflowStepProgress>> ProgressAsync(
        string id, WorkflowStatus status, IReadOnlyList<WorkflowEvent> events, CancellationToken ct = default) =>
        (await _http.GetFromJsonAsync<Progress>(Of(id, "/progress"), s_json, ct))?.Steps
            ?? new Dictionary<int, WorkflowStepProgress>();

    // The server takes the owner from the sign-in.
    public Task<Workflow> CreateAsync(
        string goal, string? workspaceId, string? projectId, string? userId, string? folderId, CancellationToken ct = default) =>
        AddAsync("/v1/workflows", goal, workspaceId, projectId, folderId, ct);

    public Task<Workflow> PlanAsync(
        string goal, string? workspaceId, string? projectId, string? userId, string? folderId, CancellationToken ct = default) =>
        AddAsync("/v1/workflows/plan", goal, workspaceId, projectId, folderId, ct);

    public async Task SavePlanAsync(string id, IReadOnlyList<RuntimeStep> steps, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var body = new
        {
            steps = steps.Select(s => new
            {
                intent = s.Intent,
                expected_outcome = s.ExpectedOutcome,
                tier = JsonNamingPolicy.CamelCase.ConvertName(s.ModelTier.ToString()),
            }),
        };
        using var content = JsonContent.Create(body);
        using var response = await _http.PutAsync(Of(id, "/plan"), content, ct);
        await EnsureAsync(response, ct);
    }

    public async Task RunAsync(string id, CancellationToken ct = default)
    {
        using var response = await _http.PostAsync(Of(id, "/run?wait=false"), content: null, ct);
        await EnsureAsync(response, ct);
    }

    public async Task CancelAsync(string id, CancellationToken ct = default)
    {
        using var response = await _http.PostAsync(Of(id, "/cancel"), content: null, ct);
        await EnsureAsync(response, ct);
    }

    public Task<string> ExportAsync(string id, CancellationToken ct = default) =>
        _http.GetStringAsync(Of(id, "/export"), ct);

    private async Task<Workflow> AddAsync(string path, string goal, string? workspaceId, string? projectId, string? folderId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Route(path));
        request.Content = JsonContent.Create(new { goal, workspace_id = workspaceId, project_id = projectId });
        if (!string.IsNullOrEmpty(folderId))
            request.Headers.Add("X-Folder-Id", folderId);
        using var response = await _http.SendAsync(request, ct);
        await EnsureAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync<Workflow>(s_json, ct))
            ?? throw new InvalidOperationException("The server sent no workflow back.");
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (ServerApi.IsRefusal(response))
            throw new InvalidOperationException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
    }

    private sealed record WorkflowList(IReadOnlyList<Workflow> Workflows);

    private sealed record EventList(IReadOnlyList<WorkflowEvent> Events);

    private sealed record Progress(Dictionary<int, WorkflowStepProgress> Steps);
}
