using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Agents.Orchestration;
using Sovrant.Agents.Swarm;
using Sovrant.Agents.Teams;

namespace Sovrant.Client.Remote;

/// <summary><see cref="ITeamWorkbench"/> backed by the Sovrant server's <c>/v1/teams</c>. Runs happen on the server.</summary>
internal sealed class RemoteTeamWorkbench(IHttpClientFactory httpClientFactory) : ITeamWorkbench
{
    private static readonly JsonSerializerOptions s_json = new()
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http = httpClientFactory.CreateClient("SovrantApi");

    private static Uri Route(string path) => new(path, UriKind.Relative);

    private static Uri Team(string id, string rest = "") => Route(ServerApi.Path($"/v1/teams/{id}") + rest);

    public async Task<IReadOnlyList<TeamWithMembers>> ListAsync(CancellationToken ct = default)
    {
        var teams = (await _http.GetFromJsonAsync<TeamList>(Route("/v1/teams"), s_json, ct))?.Teams ?? [];
        return await Task.WhenAll(teams.Select(async t => new TeamWithMembers(
            t, (await _http.GetFromJsonAsync<MemberList>(Team(t.Id, "/members"), s_json, ct))?.Members ?? [])));
    }

    public async Task<TeamInfo> CreateAsync(TeamInfo team, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(team);
        using var content = JsonContent.Create(new
        {
            name = team.Name,
            description = team.Description,
            workspaceId = team.WorkspaceId,
            projectId = team.ProjectId,
            origin = team.Origin,
        });
        using var response = await _http.PostAsync(Route("/v1/teams"), content, ct);
        await EnsureAsync(response, ct);
        var made = await response.Content.ReadFromJsonAsync<TeamInfo>(s_json, ct)
            ?? throw new InvalidOperationException("The server sent no team back.");
        await SaveProfileAsync(made.Id, new TeamRunProfile(
            team.RunMode, team.MaxConcurrent, team.FileLocksEnabled,
            team.QualityGateEnabled, team.QualityGateThreshold, team.DecompositionMode), ct);
        return made;
    }

    // The server fills in the tools of the agent the member is made from.
    public async Task AddMemberAsync(TeamMemberInfo member, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(member);
        using var content = JsonContent.Create(new
        {
            name = member.Name,
            role = member.Role.ToString(),
            template = member.Template,
            systemPrompt = member.SystemPrompt,
        });
        using var response = await _http.PostAsync(Team(member.TeamId!, "/members"), content, ct);
        await EnsureAsync(response, ct);
    }

    public async Task RemoveTeamAsync(string teamId, CancellationToken ct = default)
    {
        using var response = await _http.DeleteAsync(Team(teamId), ct);
        await EnsureAsync(response, ct);
    }

    public async Task RemoveMemberAsync(string teamId, string memberId, CancellationToken ct = default)
    {
        using var response = await _http.DeleteAsync(Route(ServerApi.Path($"/v1/teams/{teamId}/members/{memberId}")), ct);
        await EnsureAsync(response, ct);
    }

    public async Task<bool> SaveProfileAsync(string teamId, TeamRunProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        using var content = JsonContent.Create(new
        {
            run_mode = profile.RunMode.ToString(),
            max_concurrent = profile.MaxConcurrent,
            file_locks_enabled = profile.FileLocksEnabled,
            quality_gate_enabled = profile.QualityGateEnabled,
            quality_gate_threshold = profile.QualityGateThreshold,
            decomposition_mode = profile.DecompositionMode.ToString(),
        });
        using var response = await _http.PutAsync(Team(teamId, "/profile"), content, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return false;
        await EnsureAsync(response, ct);
        return true;
    }

    public async Task<TeamRunOutcome> RunAsync(EnsembleRunRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // The answer comes when the whole team is done, which the server's run time limit bounds.
        using var patient = httpClientFactory.CreateClient("SovrantApi");
        patient.Timeout = Timeout.InfiniteTimeSpan;
        using var content = JsonContent.Create(new
        {
            goal = request.Goal,
            userId = request.UserId,
            projectId = request.ProjectId,
            folderId = request.FolderId,
        });
        using var response = await patient.PostAsync(Team(request.TeamId!, "/runs"), content, ct);
        await EnsureAsync(response, ct);
        var ran = await response.Content.ReadFromJsonAsync<Ran>(s_json, ct)
            ?? throw new InvalidOperationException("The server sent no result back.");
        return new(ran.Status, ran.Output ?? string.Empty);
    }

    public async Task<SwarmConfig> GetDefaultsAsync(CancellationToken ct = default) =>
        await _http.GetFromJsonAsync<SwarmConfig>(Route("/v1/swarm/config"), ct) ?? new SwarmConfig();

    public async Task SaveDefaultsAsync(SwarmConfig config, CancellationToken ct = default)
    {
        using var content = JsonContent.Create(config);
        using var response = await _http.PutAsync(Route("/v1/swarm/config"), content, ct);
        await EnsureAsync(response, ct);
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (ServerApi.IsRefusal(response))
            throw new InvalidOperationException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
    }

    private sealed record TeamList(IReadOnlyList<TeamInfo> Teams);

    private sealed record MemberList(IReadOnlyList<TeamMemberInfo> Members);

    private sealed record Ran(string Status, string? Output);
}
