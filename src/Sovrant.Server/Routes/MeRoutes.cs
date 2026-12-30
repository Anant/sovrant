using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;
using Sovrant.Api.Config;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;
using Sovrant.Server.Middleware;

namespace Sovrant.Server.Routes;

/// <summary>
/// Self-service routes scoped to the authenticated user.
///
/// <para>Every endpoint here resolves the target user from the request's
/// identity (set by <see cref="BearerTokenMiddleware"/>) rather than from
/// the URL — there is no <c>{userId}</c> path parameter to forge.</para>
/// </summary>
internal static class MeRoutes
{
    public static void Map(WebApplication app)
    {
        // Profile.
        app.MapGet("/v1/users/me", GetMe);

        // The models the caller may use, their pick, and the settings that follow them between apps.
        app.MapGet("/v1/users/me/models", ListModels);
        app.MapGet("/v1/users/me/model", GetModel);
        app.MapPut("/v1/users/me/model", SetModel);
        app.MapGet("/v1/users/me/preferences", GetPreferences);
        app.MapPatch("/v1/users/me/preferences", PatchPreferences);

        // Per-user API tokens.
        app.MapPost("/v1/users/me/tokens", IssueToken);
        app.MapGet("/v1/users/me/tokens", ListTokens);
        app.MapDelete("/v1/users/me/tokens/{tokenId}", RevokeToken);
    }

    // ── Profile ──────────────────────────────────────────────────────────

    private static async Task<IResult> GetMe(
        HttpContext ctx, IUserService users, CancellationToken ct)
    {
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;

        var profile = await users.GetProfileAsync(userId, ct).ConfigureAwait(false);
        return profile is null
            ? Results.NotFound(new { error = "User not found." })
            : Results.Ok(profile);
    }

    // ── Model ────────────────────────────────────────────────────────────

    private static async Task<IResult> ListModels(
        string? workspace_id, HttpContext ctx, IPersonModels models, IWorkspaceService workspaces, CancellationToken ct)
    {
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;
        if (await RefuseWorkspaceAsync(ctx, workspaces, workspace_id, userId, ct).ConfigureAwait(false) is { } refused)
            return refused;

        var providers = await models.ListAsync(userId, workspace_id ?? ctx.GetWorkspaceId(), ct).ConfigureAwait(false);
        return Results.Ok(new { providers });
    }

    private static async Task<IResult> GetModel(
        string? workspace_id, HttpContext ctx, IPersonModels models, IWorkspaceService workspaces, CancellationToken ct)
    {
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;
        if (await RefuseWorkspaceAsync(ctx, workspaces, workspace_id, userId, ct).ConfigureAwait(false) is { } refused)
            return refused;

        var pick = await models.GetAsync(userId, workspace_id ?? ctx.GetWorkspaceId(), ct).ConfigureAwait(false);
        return Results.Ok(new { provider_id = pick?.ProfileId, model = pick?.Model });
    }

    private static async Task<IResult> SetModel(
        string? workspace_id, SetModelRequest req, HttpContext ctx, IPersonModels models, IWorkspaceService workspaces, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;
        if (await RefuseWorkspaceAsync(ctx, workspaces, workspace_id, userId, ct).ConfigureAwait(false) is { } refused)
            return refused;

        var problem = await models.SetAsync(userId, workspace_id ?? ctx.GetWorkspaceId(), req.ProviderId ?? string.Empty, req.Model ?? string.Empty, ct)
            .ConfigureAwait(false);
        return problem is null
            ? Results.Ok(new { provider_id = req.ProviderId, model = req.Model })
            : Results.BadRequest(new { error = problem });
    }

    // A workspace named in the query must be one the caller is in. The header is already checked.
    private static async Task<IResult?> RefuseWorkspaceAsync(
        HttpContext ctx, IWorkspaceService workspaces, string? workspaceId, string userId, CancellationToken ct) =>
        string.IsNullOrEmpty(workspaceId) || ctx.IsAdmin()
            || await workspaces.IsMemberAsync(workspaceId, userId, ct).ConfigureAwait(false)
            ? null
            : Results.Json(new { error = "Not a member of the specified workspace." }, statusCode: StatusCodes.Status403Forbidden);

    // ── Preferences ──────────────────────────────────────────────────────

    private static async Task<IResult> GetPreferences(
        HttpContext ctx, IUserPreferenceStore prefs, IWorkspaceSettingsStore settings, WebSearchOptions webSearch, CancellationToken ct)
    {
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;
        return Results.Ok(await PreferencesAsync(userId, prefs, settings, webSearch, ct).ConfigureAwait(false));
    }

    /// <summary>Saves the named values. A null or empty value goes back to the default.</summary>
    private static async Task<IResult> PatchPreferences(
        Dictionary<string, string?> changes, HttpContext ctx, IUserPreferenceStore prefs, IWorkspaceSettingsStore settings,
        WebSearchOptions webSearch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;
        if (changes.Keys.FirstOrDefault(k => !SharedPreferences.Keys.ContainsKey(k)) is { } unknown)
            return Results.BadRequest(new { error = $"There is no preference called '{unknown}'." });
        if (changes.Values.Any(v => v?.Length > 200))
            return Results.BadRequest(new { error = "A preference is at most 200 characters." });

        foreach (var (name, value) in changes)
        {
            var key = SharedPreferences.Keys[name];
            var kept = key == UserPreferenceKeys.DisplayName ? PersonName.Clean(value) : value;
            if (string.IsNullOrEmpty(kept))
                await prefs.DeleteAsync(userId, key, ct).ConfigureAwait(false);
            else
                await prefs.SetAsync(userId, key, kept, ct).ConfigureAwait(false);
        }

        return Results.Ok(await PreferencesAsync(userId, prefs, settings, webSearch, ct).ConfigureAwait(false));
    }

    private static async Task<object> PreferencesAsync(
        string userId, IUserPreferenceStore prefs, IWorkspaceSettingsStore settings, WebSearchOptions webSearch, CancellationToken ct)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, key) in SharedPreferences.Keys)
        {
            if (await prefs.GetAsync(userId, key, ct).ConfigureAwait(false) is { Length: > 0 } value)
                values[name] = value;
        }

        var defaults = await ChatDefaults.LoadAsync(userId, prefs, settings, webSearch, ct: ct).ConfigureAwait(false);
        return new
        {
            preferences = values,
            admin_max_tokens = defaults.MaxTokensSetByAdmin ? defaults.MaxTokens : null,
            admin_web_search = defaults.WebSearchSetByAdmin ? defaults.WebSearch?.ToString() : null,
        };
    }

    // ── Token management ─────────────────────────────────────────────────

    private static async Task<IResult> IssueToken(
        IssueTokenRequest req,
        HttpContext ctx,
        ITokenService tokens,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;

        if (req.ExpiresAt is { } exp)
        {
            var now = DateTimeOffset.UtcNow;
            if (exp <= now)
                return Results.BadRequest(new { error = "expires_at must be a future date." });
            if (exp > now.AddYears(2))
                return Results.BadRequest(new { error = "expires_at must be within 2 years." });
        }

        try
        {
            var result = await tokens.IssueAsync(
                userId: userId,
                name: req.Name,
                scopes: req.Scopes,
                expiresAt: req.ExpiresAt,
                ct: ct).ConfigureAwait(false);

            // The plaintext is returned exactly once. Caller must store it
            // immediately — the server cannot recover it.
            return Results.Created(
                $"/v1/users/me/tokens/{result.Token.TokenId}",
                new IssueTokenResponse
                {
                    Token = result.Token,
                    Plaintext = result.Plaintext,
                });
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            // Vanishingly rare hash collision OR FK violation. The latter
            // would mean the authenticated user_id no longer exists — treat
            // it as 401 since the identity itself is now invalid.
            return Results.Unauthorized();
        }
    }

    private static async Task<IResult> ListTokens(
        HttpContext ctx, ITokenService tokens, CancellationToken ct)
    {
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;

        var list = await tokens.ListAsync(userId, ct).ConfigureAwait(false);
        return Results.Ok(new { tokens = list, count = list.Count });
    }

    private static async Task<IResult> RevokeToken(
        string tokenId,
        HttpContext ctx,
        ITokenService tokens,
        CancellationToken ct)
    {
        if (!TryGetCallerUserId(ctx, out var userId, out var error))
            return error;

        // Ownership check — a user must not be able to revoke another
        // user's tokens by guessing IDs. We list and verify rather than
        // exposing a Get-by-id on ITokenService.
        var owned = await tokens.ListAsync(userId, ct).ConfigureAwait(false);
        if (!owned.Any(t => string.Equals(t.TokenId, tokenId, StringComparison.Ordinal)))
            return Results.NotFound(new { error = "Token not found." });

        var revoked = await tokens.RevokeAsync(tokenId, ct).ConfigureAwait(false);
        return revoked
            ? Results.Ok(new { revoked = tokenId })
            : Results.NotFound(new { error = "Token not found or already revoked." });
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    /// <summary>Pulls the authenticated user_id off the request.</summary>
    private static bool TryGetCallerUserId(HttpContext ctx, out string userId, out IResult error)
    {
        var id = ctx.GetUserId();
        if (id is null)
        {
            userId = string.Empty;
            error = Results.BadRequest(new
            {
                error = "/v1/users/me requires a per-user (svt_*) bearer token.",
            });
            return false;
        }

        userId = id;
        error = Results.Ok();
        return true;
    }
}

// ── Request/response DTOs ────────────────────────────────────────────────

internal sealed class IssueTokenRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("scopes")]
    public string? Scopes { get; init; }

    [JsonPropertyName("expires_at")]
    public DateTimeOffset? ExpiresAt { get; init; }
}

internal sealed class IssueTokenResponse
{
    [JsonPropertyName("token")]
    public required ApiToken Token { get; init; }

    /// <summary>
    /// The plaintext bearer secret — returned <b>once</b> at issuance and
    /// never recoverable. Clients must capture it immediately.
    /// </summary>
    [JsonPropertyName("plaintext")]
    public required string Plaintext { get; init; }
}

internal sealed class SetModelRequest
{
    [JsonPropertyName("provider_id")]
    public string? ProviderId { get; init; }

    [JsonPropertyName("model")]
    public string? Model { get; init; }
}
