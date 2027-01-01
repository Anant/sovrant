using System.Net.Http.Json;
using System.Text.Json;
using Sovrant.Runtime.Memory;
using Sovrant.Runtime.Paging;

namespace Sovrant.Client.Remote;

/// <summary>
/// The signed-in person's learned memory on a server (Phase 146). The server writes it as chats run there, so a
/// connected app only reads and removes it.
/// </summary>
internal sealed class RemoteMemoryStore(ServerApi api) : IMemoryStore
{
    public Task<PagedResult<LearnedPattern>> PagePatternsAsync(string project, PageRequest page, string? ownerUserId = null, CancellationToken ct = default) =>
        PageAsync<LearnedPattern>("patterns", page, ct);

    public Task<PagedResult<Instinct>> PageInstinctsAsync(PageRequest page, string? ownerUserId = null, CancellationToken ct = default) =>
        PageAsync<Instinct>("instincts", page, ct);

    public Task<PagedResult<SessionSummary>> PageSummariesAsync(string project, PageRequest page, string? ownerUserId = null, CancellationToken ct = default) =>
        PageAsync<SessionSummary>("summaries", page, ct);

    public Task RemovePatternAsync(string id, string project, CancellationToken ct = default) => RemoveAsync("patterns", id, ct);

    public Task RemoveInstinctAsync(string id, CancellationToken ct = default) => RemoveAsync("instincts", id, ct);

    public async Task<IReadOnlyList<LearnedPattern>> LoadPatternsAsync(string project, string? ownerUserId = null, CancellationToken ct = default) =>
        (await PagePatternsAsync(project, new PageRequest(0, PageRequest.MaxLimit), ownerUserId, ct)).Items;

    public async Task<IReadOnlyList<Instinct>> LoadInstinctsAsync(double minConfidence = Instinct.PruneThreshold, string? ownerUserId = null, CancellationToken ct = default) =>
        [.. (await PageInstinctsAsync(new PageRequest(0, PageRequest.MaxLimit), ownerUserId, ct)).Items.Where(i => i.Confidence >= minConfidence)];

    public async Task<IReadOnlyList<SessionSummary>> LoadSummariesAsync(string project, int maxCount = 5, string? ownerUserId = null, CancellationToken ct = default) =>
        (await PageSummariesAsync(project, new PageRequest(0, Math.Min(maxCount, PageRequest.MaxLimit)), ownerUserId, ct)).Items;

    public Task SaveSummaryAsync(SessionSummary summary, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task SavePatternAsync(LearnedPattern pattern, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task SaveInstinctAsync(Instinct instinct, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task ReinforceInstinctAsync(string id, string evidence, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task CorrectInstinctAsync(string id, string evidence, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<int> PruneInstinctsAsync(double threshold = Instinct.PruneThreshold, CancellationToken ct = default) => throw ServerApi.OnServerOnly();

    private async Task<PagedResult<T>> PageAsync<T>(string kind, PageRequest page, CancellationToken ct)
    {
        var path = $"/v1/users/me/memory?kind={kind}&offset={page.SafeOffset}&limit={page.SafeLimit}"
            + (page.SafeSearch is { } q ? $"&q={Uri.EscapeDataString(q)}" : string.Empty);
        var answer = await api.GetAsync<JsonElement?>(path, ct: ct);
        return answer is { } a
            ? new PagedResult<T>(a.GetProperty("items").Deserialize<List<T>>(JsonSerializerOptions.Web) ?? [], a.GetProperty("total").GetInt32())
            : PagedResult<T>.Empty;
    }

    private async Task RemoveAsync(string kind, string id, CancellationToken ct)
    {
        if (!await api.TryAsync(HttpMethod.Delete, ServerApi.Path($"/v1/users/me/memory/{id}") + $"?kind={kind}", ct: ct))
            throw new InvalidOperationException("The server wouldn't remove this.");
    }
}
