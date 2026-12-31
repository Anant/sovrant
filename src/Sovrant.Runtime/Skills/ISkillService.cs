using Sovrant.Runtime.Library;

namespace Sovrant.Runtime.Skills;

/// <summary>A skill Sovrant ships, as far as team skills need to know it.</summary>
public sealed record BuiltInSkill(string Name, string Description, string Command, string Instructions);

/// <summary>The skills Sovrant ships. Their names and commands are taken.</summary>
public interface IBuiltInSkills
{
    IReadOnlyList<BuiltInSkill> All { get; }
}

/// <summary>What an update from Git would change.</summary>
public sealed record SkillUpdate(string SkillId, string FromCommit, string ToCommit, IReadOnlyList<string> ChangedFiles,
    IReadOnlyList<string> ChangedScripts, IReadOnlyList<string> Diff, IReadOnlyList<string> Warnings);

/// <summary>Phase 169 - the team's skills with their permissions applied. Screens, routes and tools all use this.</summary>
public interface ISkillService
{
    /// <summary>What they can see; admins also see other people's skills that hold scripts.</summary>
    Task<IReadOnlyList<TeamSkill>> ListAsync(LibraryViewer viewer, CancellationToken ct = default);

    bool CanManage(LibraryViewer viewer, TeamSkill skill);

    bool CanAllowScripts(LibraryViewer viewer);

    Task<TeamSkill> AddAsync(LibraryViewer viewer, LibraryAudience audience, SkillPackage package, SkillSourceKind kind,
        string addedByName = "", CancellationToken ct = default);

    /// <summary>Changes a skill that was written, pasted or uploaded. Null leaves a part as it is.</summary>
    Task<TeamSkill> EditAsync(LibraryViewer viewer, string skillId, SkillMarkdown markdown, CancellationToken ct = default);

    Task<TeamSkill> SetAudienceAsync(LibraryViewer viewer, string skillId, LibraryAudience audience, CancellationToken ct = default);

    Task<TeamSkill> SetUseAsync(LibraryViewer viewer, string skillId, SkillUse use, CancellationToken ct = default);

    /// <summary>A copy of their own to edit, with scripts off.</summary>
    Task<TeamSkill> CopyAsync(LibraryViewer viewer, string skillId, string addedByName = "", CancellationToken ct = default);

    Task RemoveAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default);

    Task<TeamSkill> SetScriptsAllowedAsync(LibraryViewer viewer, string skillId, bool allowed, string adminName, CancellationToken ct = default);

    /// <summary>Every file, for reading. The SKILL.md is written out for a skill made here.</summary>
    Task<IReadOnlyList<SkillFile>> FilesAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default);

    Task<byte[]> ExportAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default);

    Task<bool> GitAdminsOnlyAsync(string workspaceId, CancellationToken ct = default);

    Task SetGitAdminsOnlyAsync(LibraryViewer viewer, bool adminsOnly, CancellationToken ct = default);

    Task<GitFind> FindAsync(LibraryViewer viewer, string address, CancellationToken ct = default);

    /// <summary>Adds the chosen folders of a find, at the commit that was looked at.</summary>
    Task<IReadOnlyList<TeamSkill>> ImportAsync(LibraryViewer viewer, LibraryAudience audience, GitFind find,
        IReadOnlyCollection<string> paths, string addedByName = "", CancellationToken ct = default);

    /// <summary>Looks for a newer version of a Git skill; null when there is none. Changes nothing but the badge.</summary>
    Task<SkillUpdate?> CheckUpdateAsync(LibraryViewer viewer, string skillId, CancellationToken ct = default);

    Task<TeamSkill> ApplyUpdateAsync(LibraryViewer viewer, string skillId, string commit, CancellationToken ct = default);

    /// <summary>The skills a chat added: team skill ids, and "builtin:name".</summary>
    Task<IReadOnlyList<string>> SessionSkillsAsync(string sessionId, CancellationToken ct = default);

    Task SetSessionSkillsAsync(string sessionId, IReadOnlyCollection<string> skills, CancellationToken ct = default);

    /// <summary>The team skills this chat may use.</summary>
    Task<IReadOnlyList<TeamSkill>> ForChatAsync(LibraryChat chat, CancellationToken ct = default);

    /// <summary>What a message of this chat is told: the added skills, the one its command names, and those that may fit.</summary>
    Task<string> NoteAsync(LibraryChat chat, string? sessionId, string message, CancellationToken ct = default);

    /// <summary>A skill of this chat by name or command, or null.</summary>
    Task<TeamSkill?> FindForChatAsync(LibraryChat chat, string nameOrCommand, CancellationToken ct = default);

    /// <summary>A file of a skill as an agent may have it: scripts only once an admin allowed them.</summary>
    Task<SkillFile> FileForChatAsync(LibraryChat chat, string nameOrCommand, string path, CancellationToken ct = default);

    /// <summary>All of a skill's files, to run one of its allowed scripts.</summary>
    Task<(SkillFile Script, IReadOnlyList<SkillFile> Files)> ScriptForChatAsync(LibraryChat chat, string nameOrCommand, string path,
        CancellationToken ct = default);
}
