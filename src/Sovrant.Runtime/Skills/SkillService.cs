using System.IO.Compression;
using System.Text;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Skills;

internal sealed class SkillService(SqliteSkillStore store, IGitSkillSource git, ISkillScanner scanner, IBuiltInSkills? builtIns) : ISkillService
{
    /// <summary>The most added-skill text sent with one message.</summary>
    private const int MaxNoteChars = 24_000;

    private static bool IsAdmin(LibraryViewer viewer) => viewer.Role.IsAtLeast(WorkspaceRole.Admin);

    // Who can use a skill follows the Library.
    private static bool InAudience(LibraryViewer viewer, TeamSkill skill) =>
        skill.WorkspaceId == viewer.WorkspaceId && skill.Scope switch
        {
            LibraryScope.Team => true,
            LibraryScope.Project => skill.ProjectId is not null && viewer.Projects.ContainsKey(skill.ProjectId),
            _ => skill.OwnerUserId == viewer.UserId,
        };

    // On a shared host a script runs on the host, so only its admins decide. Everyone owns their personal workspace.
    private static bool MayAllowScripts(LibraryViewer viewer) => viewer.ServerAdmin ?? IsAdmin(viewer);

    // An admin has to be able to read a script before allowing it, whoever added it.
    private static bool CanSee(LibraryViewer viewer, TeamSkill skill) =>
        InAudience(viewer, skill)
        || (skill.HasScripts && MayAllowScripts(viewer) && (viewer.ServerAdmin == true || skill.WorkspaceId == viewer.WorkspaceId));

    public bool CanManage(LibraryViewer viewer, TeamSkill skill)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(skill);
        return InAudience(viewer, skill) && LibraryAccess.CanAdd(viewer, skill.Scope, skill.ProjectId);
    }

    public bool CanAllowScripts(LibraryViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return MayAllowScripts(viewer);
    }

    public async Task<IReadOnlyList<TeamSkill>> ListAsync(LibraryViewer viewer, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        // A server admin also finds the skills with scripts in workspaces they aren't in, to allow them.
        var all = viewer.ServerAdmin == true
            ? await store.ListWithScriptsElsewhereAsync(viewer.WorkspaceId, ct).ConfigureAwait(false)
            : await store.ListAsync(viewer.WorkspaceId, ct).ConfigureAwait(false);
        return all.Where(s => CanSee(viewer, s)).ToList();
    }

    private async Task<TeamSkill> SeenAsync(LibraryViewer viewer, string skillId, CancellationToken ct) =>
        (await ListAsync(viewer, ct).ConfigureAwait(false)).FirstOrDefault(s => s.SkillId == skillId)
        ?? throw new SkillException("There is no such skill.");

    private async Task<TeamSkill> ManagedAsync(LibraryViewer viewer, string skillId, CancellationToken ct)
    {
        var skill = await SeenAsync(viewer, skillId, ct).ConfigureAwait(false);
        return CanManage(viewer, skill) ? skill : throw new SkillException("You can't change this skill.");
    }

    private static void Demand(LibraryViewer viewer, LibraryAudience audience)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(audience);
        if (!LibraryAccess.CanAdd(viewer, audience.Scope, audience.ProjectId))
        {
            throw new SkillException(audience.Scope switch
            {
                LibraryScope.Team => "Only workspace owners and admins can add team skills.",
                LibraryScope.Project => "You can't add skills to that project.",
                _ => "You can read skills here, but not add them.",
            });
        }
    }

    private async Task CheckNamesAsync(LibraryViewer viewer, string name, string command, string? except, CancellationToken ct)
    {
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        if (builtIns?.All.Any(b => Same(b.Name, name) || Same(b.Command, command)) == true)
            throw new SkillException($"“{name}” is built into Sovrant. Give yours another name and command.");
        var taken = (await store.ListAsync(viewer.WorkspaceId, ct).ConfigureAwait(false))
            .Any(s => s.SkillId != except && InAudience(viewer, s) && (Same(s.Name, name) || Same(s.Command, command)));
        if (taken)
            throw new SkillException($"There is already a skill called {name}, or one with the command {command}.");
    }

    public async Task<TeamSkill> AddAsync(LibraryViewer viewer, LibraryAudience audience, SkillPackage package, SkillSourceKind kind,
        string addedByName = "", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        Demand(viewer, audience);
        if (kind == SkillSourceKind.Git)
            throw new SkillException("Git skills are added with an import.");
        await scanner.ScanAsync(package.Files, ct).ConfigureAwait(false);
        return await SaveNewAsync(viewer, audience, package, new SkillOrigin(kind), addedByName, ct).ConfigureAwait(false);
    }

    private async Task<TeamSkill> SaveNewAsync(LibraryViewer viewer, LibraryAudience audience, SkillPackage package, SkillOrigin origin,
        string addedByName, CancellationToken ct)
    {
        var markdown = package.Markdown;
        var command = markdown.Command ?? "/" + markdown.Name;
        await CheckNamesAsync(viewer, markdown.Name, command, except: null, ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var skill = new TeamSkill(Guid.NewGuid().ToString("N"), viewer.WorkspaceId,
            audience.Scope == LibraryScope.Project ? audience.ProjectId : null, viewer.UserId, audience.Scope,
            markdown.Name, markdown.Description, command, markdown.Instructions, SkillUse.Added, origin, null, null, addedByName, now, now,
            package.Files.Select(f => f.Path).ToList(), package.Scripts.Select(f => f.Path).ToList());
        await store.SaveAsync(skill, package.Files, ct).ConfigureAwait(false);
        return skill;
    }

    public async Task<TeamSkill> EditAsync(LibraryViewer viewer, string skillId, SkillMarkdown markdown, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var skill = await ManagedAsync(viewer, skillId, ct).ConfigureAwait(false);
        if (skill.Origin.Kind == SkillSourceKind.Git)
            throw new SkillException("This skill follows its repository. Make a copy to edit it.");
        var command = markdown.Command ?? "/" + markdown.Name;
        await CheckNamesAsync(viewer, markdown.Name, command, skillId, ct).ConfigureAwait(false);
        skill = skill with
        {
            Name = markdown.Name,
            Description = markdown.Description,
            Command = command,
            Instructions = markdown.Instructions,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        // A SKILL.md that came with the skill is rewritten, so an export matches what is used.
        var files = await store.FilesAsync(skillId, ct).ConfigureAwait(false);
        var rewritten = files.Count == 0 ? null
            : files.Select(f => f.Path == "SKILL.md" ? f with { Content = Encoding.UTF8.GetBytes((markdown with { Command = command }).ToText()) } : f).ToList();
        if (rewritten is not null)
        {
            await scanner.ScanAsync(rewritten, ct).ConfigureAwait(false);
            // A script can read SKILL.md, so changing it asks for approval again unless an admin made the change.
            if (!MayAllowScripts(viewer) && !SameFiles(files, rewritten))
                skill = skill with { ScriptsAllowedBy = null };
        }
        await store.SaveAsync(skill, rewritten, ct).ConfigureAwait(false);
        return skill;
    }

    public async Task<TeamSkill> SetAudienceAsync(LibraryViewer viewer, string skillId, LibraryAudience audience, CancellationToken ct = default)
    {
        var skill = await ManagedAsync(viewer, skillId, ct).ConfigureAwait(false);
        Demand(viewer, audience);
        skill = skill with
        {
            Scope = audience.Scope,
            ProjectId = audience.Scope == LibraryScope.Project ? audience.ProjectId : null,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        await store.SaveAsync(skill, null, ct).ConfigureAwait(false);
        return skill;
    }

    public async Task<TeamSkill> SetUseAsync(LibraryViewer viewer, string skillId, SkillUse use, CancellationToken ct = default)
    {
        var skill = await ManagedAsync(viewer, skillId, ct).ConfigureAwait(false) with { Use = use, UpdatedAt = DateTimeOffset.UtcNow };
        await store.SaveAsync(skill, null, ct).ConfigureAwait(false);
        return skill;
    }

    public async Task<TeamSkill> CopyAsync(LibraryViewer viewer, string skillId, string addedByName = "", CancellationToken ct = default)
    {
        var skill = await SeenAsync(viewer, skillId, ct).ConfigureAwait(false);
        var files = await store.FilesAsync(skillId, ct).ConfigureAwait(false);
        var name = skill.Name[..Math.Min(skill.Name.Length, SkillMarkdown.MaxNameLength - 6)].TrimEnd('-') + "-copy";
        var markdown = new SkillMarkdown(name, skill.Description, null, skill.Instructions);
        var copied = files.Select(f => f.Path == "SKILL.md" ? f with { Content = Encoding.UTF8.GetBytes(markdown.ToText()) } : f).ToList();
        Demand(viewer, LibraryAudience.JustMe);
        return await SaveNewAsync(viewer, LibraryAudience.JustMe, new SkillPackage(markdown, copied, []),
            new SkillOrigin(SkillSourceKind.Written), addedByName, ct).ConfigureAwait(false);
    }

    public async Task RemoveAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default)
    {
        await ManagedAsync(viewer, skillId, ct).ConfigureAwait(false);
        await store.DeleteAsync(skillId, ct).ConfigureAwait(false);
    }

    public async Task<TeamSkill> SetScriptsAllowedAsync(LibraryViewer viewer, string skillId, bool allowed, string adminName, CancellationToken ct = default)
    {
        if (!CanAllowScripts(viewer))
            throw new SkillException("Only an admin can allow a skill's scripts.");
        var skill = await SeenAsync(viewer, skillId, ct).ConfigureAwait(false) with
        {
            ScriptsAllowedBy = allowed ? (string.IsNullOrWhiteSpace(adminName) ? viewer.UserId : adminName) : null,
        };
        await store.SaveAsync(skill, null, ct).ConfigureAwait(false);
        return skill;
    }

    private static bool SameFiles(IEnumerable<SkillFile> before, IEnumerable<SkillFile> after)
    {
        var old = before.ToDictionary(f => f.Path, f => f.Content, StringComparer.Ordinal);
        var now = after.ToList();
        return old.Count == now.Count && now.All(f => old.TryGetValue(f.Path, out var was) && was.AsSpan().SequenceEqual(f.Content));
    }

    private async Task<IReadOnlyList<SkillFile>> AllFilesAsync(TeamSkill skill, CancellationToken ct)
    {
        var files = await store.FilesAsync(skill.SkillId, ct).ConfigureAwait(false);
        if (files.Any(f => f.Path == "SKILL.md"))
            return files;
        var text = new SkillMarkdown(skill.Name, skill.Description, skill.Command, skill.Instructions).ToText();
        return [new SkillFile("SKILL.md", Encoding.UTF8.GetBytes(text), false), .. files];
    }

    public async Task<IReadOnlyList<SkillFile>> FilesAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default) =>
        await AllFilesAsync(await SeenAsync(viewer, skillId, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    public async Task<byte[]> ExportAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default)
    {
        var skill = await SeenAsync(viewer, skillId, ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in await AllFilesAsync(skill, ct).ConfigureAwait(false))
            {
                var entry = await zip.CreateEntry($"{skill.Name}/{file.Path}").OpenAsync(ct).ConfigureAwait(false);
                await using var closing = entry.ConfigureAwait(false);
                await entry.WriteAsync(file.Content, ct).ConfigureAwait(false);
            }
        }
        return buffer.ToArray();
    }

    public Task<bool> GitAdminsOnlyAsync(string workspaceId, CancellationToken ct = default) => store.GitAdminsOnlyAsync(workspaceId, ct);

    public Task SetGitAdminsOnlyAsync(LibraryViewer viewer, bool adminsOnly, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return IsAdmin(viewer)
            ? store.SetGitAdminsOnlyAsync(viewer.WorkspaceId, adminsOnly, ct)
            : throw new SkillException("Only workspace owners and admins can change this.");
    }

    private async Task DemandGitAsync(LibraryViewer viewer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (viewer.Role == WorkspaceRole.Viewer)
            throw new SkillException("You can read skills here, but not add them.");
        if (!IsAdmin(viewer) && await store.GitAdminsOnlyAsync(viewer.WorkspaceId, ct).ConfigureAwait(false))
            throw new SkillException("Your admin allows only admins to import from Git here.");
    }

    public async Task<GitFind> FindAsync(LibraryViewer viewer, string address, CancellationToken ct = default)
    {
        await DemandGitAsync(viewer, ct).ConfigureAwait(false);
        return await git.FindAsync(address, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TeamSkill>> ImportAsync(LibraryViewer viewer, LibraryAudience audience, GitFind find,
        IReadOnlyCollection<string> paths, string addedByName = "", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(find);
        ArgumentNullException.ThrowIfNull(paths);
        await DemandGitAsync(viewer, ct).ConfigureAwait(false);
        Demand(viewer, audience);
        var chosen = find.Skills.Where(s => paths.Contains(s.Path)).ToList();
        if (chosen.Count == 0)
            throw new SkillException("Choose at least one skill.");

        // Everything is checked before anything is saved.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var found in chosen)
        {
            var package = found.Package ?? throw new SkillException(found.Refused ?? "That skill can't be added.");
            await scanner.ScanAsync(package.Files, ct).ConfigureAwait(false);
            var command = package.Markdown.Command ?? "/" + package.Markdown.Name;
            await CheckNamesAsync(viewer, package.Markdown.Name, command, except: null, ct).ConfigureAwait(false);
            if (!names.Add(package.Markdown.Name) || !names.Add(command))
                throw new SkillException($"Two of the chosen skills are called {package.Markdown.Name}.");
        }

        var added = new List<TeamSkill>();
        foreach (var found in chosen)
        {
            added.Add(await SaveNewAsync(viewer, audience, found.Package!,
                new SkillOrigin(SkillSourceKind.Git, find.Url, found.Path, find.Commit), addedByName, ct).ConfigureAwait(false));
        }
        return added;
    }

    private async Task<(TeamSkill Skill, GitFind Find, SkillPackage Package)?> NewerAsync(LibraryViewer viewer, string skillId, CancellationToken ct)
    {
        var skill = await ManagedAsync(viewer, skillId, ct).ConfigureAwait(false);
        if (skill.Origin.Kind != SkillSourceKind.Git || skill.Origin.Url is null)
            return null;
        await DemandGitAsync(viewer, ct).ConfigureAwait(false);
        var find = await git.FindAsync(skill.Origin.Url, ct).ConfigureAwait(false);
        if (find.Commit == skill.Origin.Commit)
            return null;
        var found = find.Skills.FirstOrDefault(s => s.Path == skill.Origin.Path)
            ?? throw new SkillException("The repository no longer holds this skill. Yours stays as it is.");
        return (skill, find, found.Package ?? throw new SkillException($"The newer version can't be added: {found.Refused}"));
    }

    public async Task<SkillUpdate?> CheckUpdateAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default)
    {
        if (await NewerAsync(viewer, skillId, ct).ConfigureAwait(false) is not var (skill, find, package))
            return null;

        var old = (await store.FilesAsync(skillId, ct).ConfigureAwait(false)).ToDictionary(f => f.Path, StringComparer.Ordinal);
        var changed = package.Files.Where(f => !old.TryGetValue(f.Path, out var was) || !was.Content.AsSpan().SequenceEqual(f.Content)).ToList();
        var removed = old.Keys.Where(path => package.Files.All(f => f.Path != path)).ToList();
        if (changed.Count == 0 && removed.Count == 0)
        {
            // The repository moved on, but not this skill.
            await store.SaveAsync(skill with { Origin = skill.Origin with { Commit = find.Commit }, UpdateCommit = null }, null, ct).ConfigureAwait(false);
            return null;
        }

        var diff = new List<string>();
        foreach (var file in changed)
        {
            if (SkillFileChecks.AsText(file.Content) is not { } now)
            {
                diff.Add($"  {file.Path} (picture or PDF) changed");
                continue;
            }
            var before = old.TryGetValue(file.Path, out var was) ? SkillFileChecks.AsText(was.Content) ?? string.Empty : string.Empty;
            diff.Add($"@ {file.Path}");
            diff.AddRange(LineDiff.Of(before, now));
        }
        diff.AddRange(removed.Select(path => $"- {path} (removed)"));
        await store.SaveAsync(skill with { UpdateCommit = find.Commit }, null, ct).ConfigureAwait(false);
        return new SkillUpdate(skillId, skill.Origin.Commit!, find.Commit,
            changed.Select(f => f.Path).Concat(removed).ToList(), changed.Where(f => f.IsScript).Select(f => f.Path).ToList(), diff, package.Warnings);
    }

    public async Task<TeamSkill> ApplyUpdateAsync(LibraryViewer viewer, string skillId, string commit, CancellationToken ct = default)
    {
        if (await NewerAsync(viewer, skillId, ct).ConfigureAwait(false) is not var (skill, find, package) || find.Commit != commit)
            throw new SkillException("The repository has changed since you looked. Review the update again.");
        await scanner.ScanAsync(package.Files, ct).ConfigureAwait(false);
        var markdown = package.Markdown;
        var command = markdown.Command ?? "/" + markdown.Name;
        await CheckNamesAsync(viewer, markdown.Name, command, skillId, ct).ConfigureAwait(false);

        var old = (await store.FilesAsync(skillId, ct).ConfigureAwait(false)).ToDictionary(f => f.Path, StringComparer.Ordinal);
        // A script can load any of the skill's files, so a change to one is not what an admin allowed.
        var changed = !SameFiles(old.Values, package.Files);
        skill = skill with
        {
            Name = markdown.Name,
            Description = markdown.Description,
            Command = command,
            Instructions = markdown.Instructions,
            Origin = skill.Origin with { Commit = commit },
            UpdateCommit = null,
            ScriptsAllowedBy = changed ? null : skill.ScriptsAllowedBy,
            UpdatedAt = DateTimeOffset.UtcNow,
            Files = package.Files.Select(f => f.Path).ToList(),
            Scripts = package.Scripts.Select(f => f.Path).ToList(),
        };
        await store.SaveAsync(skill, package.Files, ct).ConfigureAwait(false);
        return skill;
    }

    public Task<IReadOnlyList<string>> SessionSkillsAsync(string sessionId, CancellationToken ct = default) => store.SessionAsync(sessionId, ct);

    public Task SetSessionSkillsAsync(string sessionId, IReadOnlyCollection<string> skills, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        ArgumentNullException.ThrowIfNull(skills);
        return store.SetSessionAsync(sessionId, skills, ct);
    }

    public async Task<IReadOnlyList<TeamSkill>> ForChatAsync(LibraryChat chat, CancellationToken ct = default)
    {
        var filter = LibraryAccess.For(chat);
        var all = await store.ListAsync(filter.WorkspaceId, ct).ConfigureAwait(false);
        return all.Where(s => s.Scope switch
            {
                LibraryScope.Team => true,
                LibraryScope.Project => s.ProjectId == filter.ProjectId && filter.ProjectId is not null,
                _ => s.OwnerUserId == filter.OwnerUserId,
            })
            // Their own comes before the project's, and the project's before the team's.
            .OrderBy(s => s.Scope).ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static TeamSkill? Named(IEnumerable<TeamSkill> skills, string nameOrCommand)
    {
        var text = (nameOrCommand ?? string.Empty).Trim();
        return skills.FirstOrDefault(s => string.Equals(s.Name, text, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.Command, text, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<TeamSkill?> FindForChatAsync(LibraryChat chat, string nameOrCommand, CancellationToken ct = default) =>
        Named(await ForChatAsync(chat, ct).ConfigureAwait(false), nameOrCommand);

    public async Task<string> NoteAsync(LibraryChat chat, string? sessionId, string message, CancellationToken ct = default)
    {
        var usable = await ForChatAsync(chat, ct).ConfigureAwait(false);
        var added = string.IsNullOrEmpty(sessionId) ? [] : await store.SessionAsync(sessionId, ct).ConfigureAwait(false);
        var command = message?.TrimStart() is ['/', ..] text ? text.Split([' ', '\n', '\r', '\t'], 2)[0] : null;

        var full = new List<(string Name, string Instructions, TeamSkill? Team)>();
        foreach (var skill in usable)
        {
            if (added.Contains(skill.SkillId) || string.Equals(skill.Command, command, StringComparison.OrdinalIgnoreCase))
                full.Add((skill.Name, skill.Instructions, skill));
        }
        foreach (var builtIn in builtIns?.All ?? [])
        {
            if (added.Contains("builtin:" + builtIn.Name))
                full.Add((builtIn.Name, builtIn.Instructions, null));
        }
        var fits = usable.Where(s => s.Use == SkillUse.Fits && full.All(f => f.Team?.SkillId != s.SkillId)).ToList();
        if (full.Count == 0 && fits.Count == 0)
            return string.Empty;

        var note = new StringBuilder();
        foreach (var (name, instructions, team) in full)
        {
            if (note.Length + instructions.Length > MaxNoteChars)
            {
                note.Append("\n## Skill: ").Append(name).Append("\nLoad it with the Skill tool before you use it.\n");
                continue;
            }
            note.Append("\n## Skill: ").Append(name).Append('\n').Append(instructions).Append('\n');
            if (team is not null)
                SkillNotes.AppendFiles(note, team);
        }
        if (note.Length > 0)
            note.Insert(0, "The person added these skills to this chat. Follow them where they apply.\n");
        if (fits.Count > 0)
        {
            note.Append("\n## Skills you can load\nWhen a task matches one, load it with the Skill tool first.\n");
            foreach (var skill in fits.Take(40))
                note.Append("- ").Append(skill.Name).Append(": ").Append(skill.Description.ReplaceLineEndings(" ")).Append('\n');
        }
        return note.ToString();
    }

    public async Task<SkillFile> FileForChatAsync(LibraryChat chat, string nameOrCommand, string path, CancellationToken ct = default)
    {
        var skill = await FindForChatAsync(chat, nameOrCommand, ct).ConfigureAwait(false) ?? throw new SkillException("This chat has no such skill.");
        var file = (await AllFilesAsync(skill, ct).ConfigureAwait(false)).FirstOrDefault(f => f.Path == path)
            ?? throw new SkillException("That skill has no such file.");
        return !file.IsScript || skill.ScriptsAllowed ? file : throw new SkillException("This skill's scripts are off until an admin allows them.");
    }

    public async Task<(SkillFile Script, IReadOnlyList<SkillFile> Files)> ScriptForChatAsync(LibraryChat chat, string nameOrCommand, string path,
        CancellationToken ct = default)
    {
        var skill = await FindForChatAsync(chat, nameOrCommand, ct).ConfigureAwait(false) ?? throw new SkillException("This chat has no such skill.");
        if (!skill.ScriptsAllowed)
            throw new SkillException("This skill's scripts are off until an admin allows them.");
        var files = await AllFilesAsync(skill, ct).ConfigureAwait(false);
        var script = files.FirstOrDefault(f => f.Path == path && f.IsScript) ?? throw new SkillException("That skill has no such script.");
        return (script, files);
    }
}

/// <summary>How a skill's files are described to an agent.</summary>
public static class SkillNotes
{
    public static void AppendFiles(StringBuilder note, TeamSkill skill)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(skill);
        var others = skill.Files.Where(f => f != "SKILL.md" && !skill.Scripts.Contains(f)).ToList();
        if (others.Count > 0)
            note.Append("Its other files (read one with the Skill tool and `file`): ").AppendJoin(", ", others).Append('\n');
        if (skill.HasScripts)
        {
            note.Append(skill.ScriptsAllowed
                ? $"Its scripts (run one with SkillScript): {string.Join(", ", skill.Scripts)}\n"
                : "Its scripts are off until an admin allows them. Don't write or run them yourself; say they are off.\n");
        }
    }
}
