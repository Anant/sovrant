using Sovrant.Runtime.Library;

#pragma warning disable CA1054, CA1056, CA1819 // an address kept as text, and file bytes
namespace Sovrant.Runtime.Skills;

/// <summary>When agents use a skill.</summary>
public enum SkillUse
{
    /// <summary>Only in chats it was added to, or by its command.</summary>
    Added,

    /// <summary>An agent may also pick it up when the task matches its description.</summary>
    Fits,
}

/// <summary>How a skill got here.</summary>
public enum SkillSourceKind
{
    Written,
    Pasted,
    Upload,
    Git,
}

/// <summary>One file of a skill, by its path inside the skill's folder.</summary>
public sealed record SkillFile(string Path, byte[] Content, bool IsScript);

/// <summary>Where a Git skill came from, pinned to one commit.</summary>
public sealed record SkillOrigin(SkillSourceKind Kind, string? Url = null, string? Path = null, string? Commit = null);

/// <summary>
/// A skill the team added (Phase 169). Who can use it follows the Library.
/// </summary>
public sealed record TeamSkill(
    string SkillId,
    string WorkspaceId,
    string? ProjectId,
    string OwnerUserId,
    LibraryScope Scope,
    string Name,
    string Description,
    string Command,
    string Instructions,
    SkillUse Use,
    SkillOrigin Origin,
    string? UpdateCommit,
    string? ScriptsAllowedBy,
    string AddedByName,
    DateTimeOffset AddedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> Scripts)
{
    public bool HasScripts => Scripts.Count > 0;

    public bool ScriptsAllowed => ScriptsAllowedBy is not null;

    /// <summary>Waiting for an admin to allow its scripts.</summary>
    public bool Waiting => HasScripts && !ScriptsAllowed;

    /// <summary>"release-notes" as "Release notes".</summary>
    public string Title => Name.Length == 0 ? Name : char.ToUpperInvariant(Name[0]) + Name[1..].Replace('-', ' ');
}

/// <summary>Why a skill was refused; the message is for the person.</summary>
public sealed class SkillException : Sovrant.Api.Errors.SovrantException
{
    public SkillException() : this("That skill can't be used.") { }
    public SkillException(string message) : base(message) { }
    public SkillException(string message, Exception? inner) : base(message, inner) { }
}
