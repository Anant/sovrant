using System.Text;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Skills;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;
using Sovrant.Server.Middleware;

namespace Sovrant.Server.Routes;

/// <summary>
/// Phase 169 — the team's own skills. Every call acts as the signed-in person; what they can see, add, change and allow
/// is the skill service's decision, the same as in the apps. <c>/v1/skills</c> lists the skills Sovrant ships.
/// </summary>
internal static class TeamSkillRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/team-skills", List);
        app.MapGet("/v1/team-skills/{id}", Get);
        app.MapGet("/v1/team-skills/{id}/export", Export);
        app.MapPost("/v1/team-skills", Add);
        app.MapPost("/v1/team-skills/zip", AddZip);
        app.MapPost("/v1/team-skills/git/find", Find);
        app.MapPost("/v1/team-skills/git/import", Import);
        app.MapPost("/v1/team-skills/{id}/copy", Copy);
        app.MapPatch("/v1/team-skills/{id}", Update);
        app.MapPut("/v1/team-skills/{id}/scripts", Scripts);
        app.MapGet("/v1/team-skills/{id}/update", CheckUpdate);
        app.MapPost("/v1/team-skills/{id}/update", ApplyUpdate);
        app.MapDelete("/v1/team-skills/{id}", Remove);
        app.MapPut("/v1/team-skills-settings", Settings);
        app.MapGet("/v1/sessions/{sessionId}/skills", SessionGet);
        app.MapPut("/v1/sessions/{sessionId}/skills", SessionPut);
    }

    private static Task<IResult> List(HttpContext ctx, ILibraryService library, ISkillService skills, string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer => Results.Ok(new
        {
            skills = (await skills.ListAsync(viewer, ct).ConfigureAwait(false)).Select(s => TeamSkillDto.From(skills, viewer, s)).ToList(),
            git_admins_only = await skills.GitAdminsOnlyAsync(viewer.WorkspaceId, ct).ConfigureAwait(false),
        }), ct);

    private static Task<IResult> Get(string id, HttpContext ctx, ILibraryService library, ISkillService skills, string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, skill) =>
        {
            var files = await skills.FilesAsync(viewer, id, ct).ConfigureAwait(false);
            return Results.Ok(new
            {
                skill = TeamSkillDto.From(skills, viewer, skill),
                instructions = skill.Instructions,
                files = files.Select(f => new { path = f.Path, script = f.IsScript, size = f.Content.Length, text = Text(f) }).ToList(),
            });
        }, ct);

    private static Task<IResult> Export(string id, HttpContext ctx, ILibraryService library, ISkillService skills, string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, skill) =>
            Results.File(await skills.ExportAsync(viewer, id, ct).ConfigureAwait(false), "application/zip", skill.Name + ".zip"), ct);

    // A written or pasted skill: either the whole SKILL.md, or its parts.
    private static Task<IResult> Add(HttpContext ctx, AddTeamSkillRequest req, ILibraryService library, ISkillService skills,
        string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (!TryAudience(req.Scope, req.ProjectId, out var audience))
                return BadScope();
            var markdown = req.SkillMd is not null ? SkillMarkdown.Parse(req.SkillMd)
                : SkillMarkdown.Checked(req.Name, req.Description, req.Command, req.Instructions);
            var file = new SkillFile("SKILL.md", Encoding.UTF8.GetBytes(req.SkillMd ?? markdown.ToText()), false);
            var package = SkillFileChecks.Check([(file.Path, file.Content)]) with { Markdown = markdown };
            var kind = req.SkillMd is not null ? SkillSourceKind.Pasted : SkillSourceKind.Written;
            return Created(skills, viewer, await skills.AddAsync(viewer, audience!, package, kind, ctx.GetUserId()!, ct).ConfigureAwait(false));
        }, ct);

    private static Task<IResult> AddZip(HttpContext ctx, ILibraryService library, ISkillService skills, string? scope, string? project_id,
        string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (!TryAudience(scope, project_id, out var audience))
                return BadScope();
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = SkillFileChecks.MaxZipBytes + 1;
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (copy.Length + read > SkillFileChecks.MaxZipBytes)
                    return Results.Json(new { error = "A zip can be up to 5 MB." }, statusCode: StatusCodes.Status413PayloadTooLarge);
                await copy.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            var package = SkillFileChecks.Check(SkillFileChecks.Unzip(copy.ToArray()));
            return Created(skills, viewer, await skills.AddAsync(viewer, audience!, package, SkillSourceKind.Upload, ctx.GetUserId()!, ct).ConfigureAwait(false));
        }, ct);

    private static Task<IResult> Find(HttpContext ctx, FindSkillsRequest req, ILibraryService library, ISkillService skills,
        string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            var find = await skills.FindAsync(viewer, req.Address ?? string.Empty, ct).ConfigureAwait(false);
            return Results.Ok(new
            {
                url = find.Url,
                commit = find.Commit,
                skills = find.Skills.Select(s => new
                {
                    path = s.Path,
                    name = s.Package?.Markdown.Name,
                    description = s.Package?.Markdown.Description,
                    instructions = s.Package?.Markdown.Instructions,
                    files = s.Package?.Files.Select(f => new { path = f.Path, script = f.IsScript, text = Text(f) }),
                    warnings = s.Package?.Warnings,
                    refused = s.Refused,
                }),
            });
        }, ct);

    private static Task<IResult> Import(HttpContext ctx, ImportSkillsRequest req, ILibraryService library, ISkillService skills,
        string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (!TryAudience(req.Scope, req.ProjectId, out var audience))
                return BadScope();
            var find = await skills.FindAsync(viewer, req.Address ?? string.Empty, ct).ConfigureAwait(false);
            // What is saved is what was looked at.
            if (find.Commit != req.Commit)
                return Results.Conflict(new { error = "The repository has changed. Look at it again before you import." });
            var added = await skills.ImportAsync(viewer, audience!, find, req.Paths ?? [], ctx.GetUserId()!, ct).ConfigureAwait(false);
            return Results.Json(new { skills = added.Select(s => TeamSkillDto.From(skills, viewer, s)) }, statusCode: StatusCodes.Status201Created);
        }, ct);

    private static Task<IResult> Copy(string id, HttpContext ctx, ILibraryService library, ISkillService skills, string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, _) =>
            Created(skills, viewer, await skills.CopyAsync(viewer, id, ctx.GetUserId()!, ct).ConfigureAwait(false)), ct);

    private static Task<IResult> Update(string id, HttpContext ctx, UpdateTeamSkillRequest req, ILibraryService library, ISkillService skills,
        string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, skill) =>
        {
            LibraryAudience? audience = null;
            if (req.Scope is not null && !TryAudience(req.Scope, req.ProjectId, out audience))
                return BadScope();
            var use = req.Use?.ToUpperInvariant() switch { "ADDED" => SkillUse.Added, "FITS" => SkillUse.Fits, _ => (SkillUse?)null };
            if (req.Use is not null && use is null)
                return Results.BadRequest(new { error = "'use' is added or fits." });

            if (req.SkillMd is not null)
                skill = await skills.EditAsync(viewer, id, SkillMarkdown.Parse(req.SkillMd), ct).ConfigureAwait(false);
            if (audience is not null)
                skill = await skills.SetAudienceAsync(viewer, id, audience, ct).ConfigureAwait(false);
            if (use is { } value)
                skill = await skills.SetUseAsync(viewer, id, value, ct).ConfigureAwait(false);
            return Results.Ok(TeamSkillDto.From(skills, viewer, skill));
        }, ct);

    private static Task<IResult> Scripts(string id, HttpContext ctx, AllowScriptsRequest req, ILibraryService library, ISkillService skills,
        string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, _) =>
            skills.CanAllowScripts(viewer)
                ? Results.Ok(TeamSkillDto.From(skills, viewer,
                    await skills.SetScriptsAllowedAsync(viewer, id, req.Allowed, ctx.GetUserId()!, ct).ConfigureAwait(false)))
                : Results.Json(new { error = "Only an admin can allow a skill's scripts." }, statusCode: StatusCodes.Status403Forbidden), ct);

    private static Task<IResult> CheckUpdate(string id, HttpContext ctx, ILibraryService library, ISkillService skills, string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, _) =>
        {
            var update = await skills.CheckUpdateAsync(viewer, id, ct).ConfigureAwait(false);
            return update is null ? Results.NoContent() : Results.Ok(new
            {
                from = update.FromCommit,
                to = update.ToCommit,
                changed_files = update.ChangedFiles,
                changed_scripts = update.ChangedScripts,
                diff = update.Diff,
                warnings = update.Warnings,
            });
        }, ct);

    private static Task<IResult> ApplyUpdate(string id, HttpContext ctx, ApplySkillUpdateRequest req, ILibraryService library, ISkillService skills,
        string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, _) =>
            Results.Ok(TeamSkillDto.From(skills, viewer,
                await skills.ApplyUpdateAsync(viewer, id, req.Commit ?? string.Empty, ct).ConfigureAwait(false))), ct);

    private static Task<IResult> Remove(string id, HttpContext ctx, ILibraryService library, ISkillService skills, string? workspace_id, CancellationToken ct) =>
        WithSkill(id, ctx, library, skills, workspace_id, async (viewer, _) =>
        {
            await skills.RemoveAsync(viewer, id, ct).ConfigureAwait(false);
            return Results.NoContent();
        }, ct);

    private static Task<IResult> Settings(HttpContext ctx, SkillSettingsRequest req, ILibraryService library, ISkillService skills,
        string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            await skills.SetGitAdminsOnlyAsync(viewer, req.GitAdminsOnly, ct).ConfigureAwait(false);
            return Results.NoContent();
        }, ct);

    // What the chat carries, and the team skills it could: what a skill picker needs.
    private static async Task<IResult> SessionGet(string sessionId, HttpContext ctx, ILibraryService library, ISkillService skills,
        ISessionStore sessions, string? workspace_id, CancellationToken ct)
    {
        if (await OwnSessionAsync(ctx, sessionId, sessions, ct).ConfigureAwait(false) is not { } id)
            return Results.NotFound();
        var me = ctx.GetUserId()!;
        var workspace = workspace_id ?? ctx.GetWorkspaceId() ?? WorkspaceIdentity.DefaultPersonalFor(me);
        IReadOnlyList<TeamSkillDto> available = [];
        if (await library.ViewerAsync(me, workspace, ct).ConfigureAwait(false) is not null
            && await library.ChatAsync(me, id, workspace, ct).ConfigureAwait(false) is { } chat
            && await library.ViewerAsync(me, chat.WorkspaceId, ct).ConfigureAwait(false) is { } viewer)
        {
            available = (await skills.ForChatAsync(chat, ct).ConfigureAwait(false)).Select(s => TeamSkillDto.From(skills, viewer, s)).ToList();
        }
        return Results.Ok(new { skills = await skills.SessionSkillsAsync(id, ct).ConfigureAwait(false), available });
    }

    private static async Task<IResult> SessionPut(string sessionId, HttpContext ctx, SessionSkillsRequest req, ISkillService skills,
        ISessionStore sessions, CancellationToken ct)
    {
        if (await OwnSessionAsync(ctx, sessionId, sessions, ct).ConfigureAwait(false) is not { } id)
            return Results.NotFound();
        if (req.Skills is null || req.Skills.Count > 50)
            return Results.BadRequest(new { error = "'skills' is a list of up to 50 team skill ids or builtin:name." });
        await skills.SetSessionSkillsAsync(id, req.Skills, ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    // Only the person whose chat it is chooses what it carries.
    private static async Task<string?> OwnSessionAsync(HttpContext ctx, string sessionId, ISessionStore sessions, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me || !InputValidation.IsValidSessionId(sessionId))
            return null;
        var id = IRuntimeSessionPool.PersistenceId(sessionId);
        var owner = await sessions.GetOwnerAsync(id, ct).ConfigureAwait(false);
        return owner is null || string.Equals(owner, me, StringComparison.Ordinal) ? id : null;
    }

    private static async Task<IResult> AsViewer(HttpContext ctx, ILibraryService library, string? workspaceId,
        Func<LibraryViewer, Task<IResult>> act, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        var workspace = workspaceId ?? ctx.GetWorkspaceId() ?? WorkspaceIdentity.DefaultPersonalFor(me);
        if (await library.ViewerAsync(me, workspace, ct).ConfigureAwait(false) is not { } viewer)
            return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
        try
        {
            return await act(viewer).ConfigureAwait(false);
        }
        catch (SkillException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    // A skill the caller can't see answers like one that doesn't exist.
    private static Task<IResult> WithSkill(string id, HttpContext ctx, ILibraryService library, ISkillService skills, string? workspaceId,
        Func<LibraryViewer, TeamSkill, Task<IResult>> act, CancellationToken ct) =>
        AsViewer(ctx, library, workspaceId, async viewer =>
            (await skills.ListAsync(viewer, ct).ConfigureAwait(false)).FirstOrDefault(s => s.SkillId == id) is { } skill
                ? await act(viewer, skill).ConfigureAwait(false)
                : Results.NotFound(), ct);

    private static string? Text(SkillFile file)
    {
        if (Array.IndexOf(file.Content, (byte)0) >= 0 || file.Content.AsSpan().StartsWith("%PDF"u8))
            return null;
        return Encoding.UTF8.GetString(file.Content);
    }

    private static IResult Created(ISkillService skills, LibraryViewer viewer, TeamSkill skill) =>
        Results.Json(TeamSkillDto.From(skills, viewer, skill), statusCode: StatusCodes.Status201Created);

    private static IResult BadScope() => Results.BadRequest(new { error = "'scope' is me, project (with 'project_id') or team." });

    private static bool TryAudience(string? scope, string? projectId, out LibraryAudience? audience)
    {
        audience = scope?.ToUpperInvariant() switch
        {
            null or "" or "ME" => LibraryAudience.JustMe,
            "PROJECT" when !string.IsNullOrEmpty(projectId) => new LibraryAudience(LibraryScope.Project, projectId),
            "TEAM" => new LibraryAudience(LibraryScope.Team),
            _ => null,
        };
        return audience is not null;
    }
}

internal sealed record AddTeamSkillRequest(
    [property: JsonPropertyName("skill_md")] string? SkillMd,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("command")] string? Command,
    [property: JsonPropertyName("instructions")] string? Instructions,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("project_id")] string? ProjectId);

internal sealed record UpdateTeamSkillRequest(
    [property: JsonPropertyName("skill_md")] string? SkillMd,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("use")] string? Use);

internal sealed record FindSkillsRequest([property: JsonPropertyName("address")] string? Address);

internal sealed record ImportSkillsRequest(
    [property: JsonPropertyName("address")] string? Address,
    [property: JsonPropertyName("commit")] string? Commit,
    [property: JsonPropertyName("paths")] IReadOnlyList<string>? Paths,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("project_id")] string? ProjectId);

internal sealed record AllowScriptsRequest([property: JsonPropertyName("allowed")] bool Allowed);

internal sealed record ApplySkillUpdateRequest([property: JsonPropertyName("commit")] string? Commit);

internal sealed record SkillSettingsRequest([property: JsonPropertyName("git_admins_only")] bool GitAdminsOnly);

internal sealed record SessionSkillsRequest([property: JsonPropertyName("skills")] IReadOnlyList<string>? Skills);

#pragma warning disable CA1308 // the API's values are lower case
internal sealed record TeamSkillDto(
    [property: JsonPropertyName("skill_id")] string SkillId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("command")] string Command,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("use")] string Use,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("source_url")] string? SourceUrl,
    [property: JsonPropertyName("commit")] string? Commit,
    [property: JsonPropertyName("update_commit")] string? UpdateCommit,
    [property: JsonPropertyName("files")] IReadOnlyList<string> Files,
    [property: JsonPropertyName("scripts")] IReadOnlyList<string> Scripts,
    [property: JsonPropertyName("scripts_allowed_by")] string? ScriptsAllowedBy,
    [property: JsonPropertyName("can_manage")] bool CanManage,
    [property: JsonPropertyName("added_at")] DateTimeOffset AddedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("workspace_id")] string WorkspaceId,
    [property: JsonPropertyName("owner_user_id")] string OwnerUserId,
    [property: JsonPropertyName("instructions")] string Instructions,
    [property: JsonPropertyName("added_by_name")] string AddedByName,
    [property: JsonPropertyName("source_path")] string? SourcePath)
{
    public static TeamSkillDto From(ISkillService skills, LibraryViewer viewer, TeamSkill s) => new(
        s.SkillId, s.Name, s.Description, s.Command, s.Scope.ToString().ToLowerInvariant(), s.ProjectId,
        s.Use.ToString().ToLowerInvariant(), s.Origin.Kind.ToString().ToLowerInvariant(), s.Origin.Url, s.Origin.Commit,
        s.UpdateCommit, s.Files, s.Scripts, s.ScriptsAllowedBy, skills.CanManage(viewer, s), s.AddedAt, s.UpdatedAt,
        s.WorkspaceId, s.OwnerUserId, s.Instructions, s.AddedByName, s.Origin.Path);
}
#pragma warning restore CA1308
