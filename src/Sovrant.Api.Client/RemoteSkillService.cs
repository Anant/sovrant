using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Skills;
using static Sovrant.Client.Remote.RemoteLibraryService;

namespace Sovrant.Client.Remote;

/// <summary>
/// The team's skills on a server (Phase 146). The server checks every file and decides who may change a skill
/// or allow its scripts; a chat's use of them happens there, so those calls are not offered here.
/// </summary>
public sealed class RemoteSkillService : ISkillService
{
    private readonly HttpClient _http;

    public RemoteSkillService(IHttpClientFactory httpClientFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        _http = httpClientFactory.CreateClient("SovrantApi");
    }

    public async Task<IReadOnlyList<TeamSkill>> ListAsync(LibraryViewer viewer, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, Address("/v1/team-skills", viewer), null, ct);
        var answer = await response.Content.ReadFromJsonAsync<SkillList>(Json, ct);
        return answer?.Skills.Select(s => s.ToSkill()).ToList() ?? [];
    }

    public bool CanManage(LibraryViewer viewer, TeamSkill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        return LibraryAccess.CanManage(viewer, skill);
    }

    public bool CanAllowScripts(LibraryViewer viewer) => LibraryAccess.CanAllowScripts(viewer);

    public async Task<TeamSkill> AddAsync(LibraryViewer viewer, LibraryAudience audience, SkillPackage package, SkillSourceKind kind,
        string addedByName = "", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(audience);
        ArgumentNullException.ThrowIfNull(package);
        var scope = Lower(audience.Scope);
        if (kind == SkillSourceKind.Upload)
        {
            var address = Address("/v1/team-skills/zip", viewer) + $"&scope={scope}"
                + (audience.ProjectId is null ? string.Empty : $"&project_id={Uri.EscapeDataString(audience.ProjectId)}");
            using var zip = new ByteArrayContent(Zip(package.Files));
            return await SkillAsync(HttpMethod.Post, address, zip, ct);
        }

        var markdown = package.Markdown;
        var file = package.Files.FirstOrDefault(f => f.Path == "SKILL.md");
        using var body = JsonContent.Create(kind == SkillSourceKind.Pasted
            ? (object)new { skill_md = file is null ? markdown.ToText() : Encoding.UTF8.GetString(file.Content), scope, project_id = audience.ProjectId }
            : new
            {
                name = markdown.Name,
                description = markdown.Description,
                command = markdown.Command,
                instructions = markdown.Instructions,
                scope,
                project_id = audience.ProjectId,
            });
        return await SkillAsync(HttpMethod.Post, Address("/v1/team-skills", viewer), body, ct);
    }

    public Task<TeamSkill> EditAsync(LibraryViewer viewer, string skillId, SkillMarkdown markdown, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        return PatchAsync(viewer, skillId, new { skill_md = markdown.ToText() }, ct);
    }

    public Task<TeamSkill> SetAudienceAsync(LibraryViewer viewer, string skillId, LibraryAudience audience, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(audience);
        return PatchAsync(viewer, skillId, new { scope = Lower(audience.Scope), project_id = audience.ProjectId }, ct);
    }

    public Task<TeamSkill> SetUseAsync(LibraryViewer viewer, string skillId, SkillUse use, CancellationToken ct = default) =>
        PatchAsync(viewer, skillId, new { use = Lower(use) }, ct);

    public Task<TeamSkill> CopyAsync(LibraryViewer viewer, string skillId, string addedByName = "", CancellationToken ct = default) =>
        SkillAsync(HttpMethod.Post, Skill(viewer, skillId, "/copy"), null, ct);

    public async Task RemoveAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Delete, Skill(viewer, skillId, string.Empty), null, ct);
    }

    public async Task<TeamSkill> SetScriptsAllowedAsync(LibraryViewer viewer, string skillId, bool allowed, string adminName, CancellationToken ct = default)
    {
        using var body = JsonContent.Create(new { allowed });
        return await SkillAsync(HttpMethod.Put, Skill(viewer, skillId, "/scripts"), body, ct);
    }

    public async Task<IReadOnlyList<SkillFile>> FilesAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, Skill(viewer, skillId, string.Empty), null, ct);
        var answer = await response.Content.ReadFromJsonAsync<SkillDetail>(Json, ct);
        var scripts = answer?.Skill.Scripts ?? [];
        // The export carries every file, the ones that aren't text too.
        using var zip = new ZipArchive(new MemoryStream(await ExportAsync(viewer, skillId, ct)), ZipArchiveMode.Read);
        var files = new List<SkillFile>();
        foreach (var listed in answer?.Files ?? [])
        {
            var entry = zip.GetEntry(listed.Path) ?? zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/" + listed.Path, StringComparison.Ordinal));
            using var copy = new MemoryStream();
            if (entry is not null)
            {
                await using var source = await entry.OpenAsync(ct);
                await source.CopyToAsync(copy, ct);
            }
            files.Add(new SkillFile(listed.Path, copy.ToArray(), scripts.Contains(listed.Path, StringComparer.Ordinal)));
        }
        return files;
    }

    public async Task<byte[]> ExportAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, Skill(viewer, skillId, "/export"), null, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<bool> GitAdminsOnlyAsync(string workspaceId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, $"/v1/team-skills?workspace_id={Uri.EscapeDataString(workspaceId)}", null, ct);
        return (await response.Content.ReadFromJsonAsync<SkillList>(Json, ct))?.GitAdminsOnly ?? false;
    }

    public async Task SetGitAdminsOnlyAsync(LibraryViewer viewer, bool adminsOnly, CancellationToken ct = default)
    {
        using var body = JsonContent.Create(new { git_admins_only = adminsOnly });
        using var response = await SendAsync(HttpMethod.Put, Address("/v1/team-skills-settings", viewer), body, ct);
    }

    public async Task<GitFind> FindAsync(LibraryViewer viewer, string address, CancellationToken ct = default)
    {
        using var body = JsonContent.Create(new { address });
        using var response = await SendAsync(HttpMethod.Post, Address("/v1/team-skills/git/find", viewer), body, ct);
        var answer = (await response.Content.ReadFromJsonAsync<Found>(Json, ct))!;
        // Import sends the address again, so what the person typed is kept as the address.
        return new GitFind(address, string.Empty, answer.Commit,
            [.. answer.Skills.Select(s => new FoundSkill(s.Path, s.ToPackage(), s.Refused))]);
    }

    public async Task<IReadOnlyList<TeamSkill>> ImportAsync(LibraryViewer viewer, LibraryAudience audience, GitFind find,
        IReadOnlyCollection<string> paths, string addedByName = "", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(audience);
        ArgumentNullException.ThrowIfNull(find);
        using var body = JsonContent.Create(new { address = find.Url, commit = find.Commit, paths, scope = Lower(audience.Scope), project_id = audience.ProjectId });
        using var response = await SendAsync(HttpMethod.Post, Address("/v1/team-skills/git/import", viewer), body, ct);
        return (await response.Content.ReadFromJsonAsync<SkillList>(Json, ct))?.Skills.Select(s => s.ToSkill()).ToList() ?? [];
    }

    public async Task<SkillUpdate?> CheckUpdateAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, Skill(viewer, skillId, "/update"), null, ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return null;
        var u = (await response.Content.ReadFromJsonAsync<Update>(Json, ct))!;
        return new SkillUpdate(skillId, u.From, u.To, u.ChangedFiles, u.ChangedScripts, u.Diff, u.Warnings);
    }

    public async Task<TeamSkill> ApplyUpdateAsync(LibraryViewer viewer, string skillId, string commit, CancellationToken ct = default)
    {
        using var body = JsonContent.Create(new { commit });
        return await SkillAsync(HttpMethod.Post, Skill(viewer, skillId, "/update"), body, ct);
    }

    public async Task<IReadOnlyList<string>> SessionSkillsAsync(string sessionId, CancellationToken ct = default) =>
        (await SessionAsync(sessionId, null, ct))?.Skills ?? [];

    public async Task SetSessionSkillsAsync(string sessionId, IReadOnlyCollection<string> skills, CancellationToken ct = default)
    {
        using var body = JsonContent.Create(new { skills });
        using var response = await SendAsync(HttpMethod.Put, $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/skills", body, ct);
    }

    public async Task<IReadOnlyList<TeamSkill>> ForChatAsync(LibraryChat chat, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        // A chat with no id yet asks as a new one would.
        var session = Sessions.TryGetValue(chat, out var id) ? id : "new";
        return (await SessionAsync(session, chat.WorkspaceId, ct))?.Available.Select(s => s.ToSkill()).ToList() ?? [];
    }

    public Task<string> NoteAsync(LibraryChat chat, string? sessionId, string message, CancellationToken ct = default) =>
        throw ServerApi.OnServerOnly();

    public Task<TeamSkill?> FindForChatAsync(LibraryChat chat, string nameOrCommand, CancellationToken ct = default) =>
        throw ServerApi.OnServerOnly();

    public Task<SkillFile> FileForChatAsync(LibraryChat chat, string nameOrCommand, string path, CancellationToken ct = default) =>
        throw ServerApi.OnServerOnly();

    public Task<(SkillFile Script, IReadOnlyList<SkillFile> Files)> ScriptForChatAsync(LibraryChat chat, string nameOrCommand, string path,
        CancellationToken ct = default) => throw ServerApi.OnServerOnly();

    // Null when the chat isn't this person's to see.
    private async Task<SessionAnswer?> SessionAsync(string sessionId, string? workspaceId, CancellationToken ct)
    {
        var address = $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/skills"
            + (workspaceId is null ? string.Empty : $"?workspace_id={Uri.EscapeDataString(workspaceId)}");
        using var response = await _http.GetAsync(new Uri(address, UriKind.Relative), ct);
        if (ServerApi.IsRefusal(response))
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SessionAnswer>(Json, ct);
    }

    private Task<TeamSkill> PatchAsync(LibraryViewer viewer, string skillId, object change, CancellationToken ct) =>
        SendPatchAsync(Skill(viewer, skillId, string.Empty), change, ct);

    private async Task<TeamSkill> SendPatchAsync(string address, object change, CancellationToken ct)
    {
        using var body = JsonContent.Create(change);
        return await SkillAsync(HttpMethod.Patch, address, body, ct);
    }

    private async Task<TeamSkill> SkillAsync(HttpMethod method, string address, HttpContent? body, CancellationToken ct)
    {
        using var response = await SendAsync(method, address, body, ct);
        return (await response.Content.ReadFromJsonAsync<SkillDto>(Json, ct))!.ToSkill();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string address, HttpContent? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(address, UriKind.Relative)) { Content = body };
        var response = await _http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return response;
        using (response)
        {
            if (!ServerApi.IsRefusal(response) && response.StatusCode is not HttpStatusCode.RequestEntityTooLarge)
                response.EnsureSuccessStatusCode();
            var (message, _) = await ServerApi.ReadRefusalAsync(response, ct);
            throw new SkillException(message);
        }
    }

    private static byte[] Zip(IReadOnlyList<SkillFile> files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                using var entry = zip.CreateEntry(file.Path).Open();
                entry.Write(file.Content);
            }
        }
        return buffer.ToArray();
    }

    private static string Address(string path, LibraryViewer viewer) => $"{path}?workspace_id={Uri.EscapeDataString(viewer.WorkspaceId)}";

    private static string Skill(LibraryViewer viewer, string skillId, string suffix) =>
        Address($"/v1/team-skills/{Uri.EscapeDataString(skillId)}{suffix}", viewer);

    private sealed record SkillList(List<SkillDto> Skills, bool GitAdminsOnly);

    private sealed record SessionAnswer(List<string> Skills, List<SkillDto> Available);

    private sealed record SkillDetail(SkillDto Skill, List<ListedFile> Files);

    private sealed record ListedFile(string Path, bool Script, string? Text);

    private sealed record Found(string Commit, List<FoundDto> Skills);

    private sealed record FoundDto(string Path, List<ListedFile>? Files, List<string>? Warnings, string? Refused)
    {
        public SkillPackage? ToPackage()
        {
            if (Files?.FirstOrDefault(f => f.Path == "SKILL.md")?.Text is not { } markdown)
                return null;
            return new SkillPackage(SkillMarkdown.Parse(markdown),
                [.. Files.Select(f => new SkillFile(f.Path, Encoding.UTF8.GetBytes(f.Text ?? string.Empty), f.Script))],
                Warnings ?? []);
        }
    }

    private sealed record Update(string From, string To, List<string> ChangedFiles, List<string> ChangedScripts,
        List<string> Diff, List<string> Warnings);

    private sealed record SkillDto(string SkillId, string WorkspaceId, string? ProjectId, string OwnerUserId, LibraryScope Scope,
        string Name, string Description, string Command, string Instructions, SkillUse Use, SkillSourceKind Source, string? SourceUrl,
        string? SourcePath, string? Commit, string? UpdateCommit, string? ScriptsAllowedBy, string AddedByName,
        DateTimeOffset AddedAt, DateTimeOffset UpdatedAt, List<string> Files, List<string> Scripts)
    {
        public TeamSkill ToSkill() => new(SkillId, WorkspaceId, ProjectId, OwnerUserId, Scope, Name, Description, Command, Instructions,
            Use, new SkillOrigin(Source, SourceUrl, SourcePath, Commit), UpdateCommit, ScriptsAllowedBy, AddedByName, AddedAt, UpdatedAt,
            Files, Scripts);
    }
}
