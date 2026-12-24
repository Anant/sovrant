using System.Text.Json.Serialization;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Runtime.Folders;

/// <summary>A list of folders on disk, as Sovrant Server sends it to connected apps.</summary>
/// <param name="Owner">Whose list applies.</param>
/// <param name="ProjectId">The project, when it is a project's list.</param>
/// <param name="Folders">The folders on the list.</param>
/// <param name="AddedForChat">Folders allowed for this conversation only.</param>
/// <param name="SaveHere">Where new files go.</param>
/// <param name="AsksFirst">Whether a folder that is not listed needs approval.</param>
/// <param name="CanEdit">Whether the caller may change the list that applies.</param>
/// <param name="AdminLimit">What the admin limit means, as a sentence.</param>
public sealed record DiskFoldersDto(
    [property: JsonPropertyName("owner"), JsonConverter(typeof(JsonStringEnumConverter<FolderOwner>))] FolderOwner Owner,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("folders")] IReadOnlyList<string> Folders,
    [property: JsonPropertyName("added_for_chat")] IReadOnlyList<string> AddedForChat,
    [property: JsonPropertyName("save_here")] string? SaveHere,
    [property: JsonPropertyName("asks_first")] bool AsksFirst,
    [property: JsonPropertyName("can_edit")] bool CanEdit,
    [property: JsonPropertyName("admin_limit")] string? AdminLimit);

/// <summary>Why a folder cannot be chosen, and one to offer instead.</summary>
public sealed record FolderCheckDto(
    [property: JsonPropertyName("problem")] string? Problem,
    [property: JsonPropertyName("suggestion")] string? Suggestion);

/// <summary>What a person asked Sovrant to remember.</summary>
public sealed record RememberedApprovalsDto([property: JsonPropertyName("approvals")] IReadOnlyList<RememberedApprovalDto> Approvals);

/// <summary>One remembered approval.</summary>
public sealed record RememberedApprovalDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind"), JsonConverter(typeof(JsonStringEnumConverter<RememberedApprovalKind>))] RememberedApprovalKind Kind,
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("holds")] string Holds);
