using System.Text.Json.Serialization;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Projects;

/// <summary>An isolated container within a workspace that groups related work.</summary>
public sealed record Project
{
    [JsonPropertyName("project_id")]
    public required string ProjectId { get; init; }

    [JsonPropertyName("workspace_id")]
    public required string WorkspaceId { get; init; }

    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("slug")]
    public required string Slug { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("updated_at")]
    public DateTimeOffset UpdatedAt { get; init; }

    [JsonPropertyName("archived_at")]
    public DateTimeOffset? ArchivedAt { get; init; }

    /// <summary>Who can open the project: every workspace member (Team) or only its members and admins (Private).</summary>
    [JsonPropertyName("visibility")]
    public ProjectVisibility Visibility { get; init; } = ProjectVisibility.Team;
}

/// <summary>Phase 149 — who can open a project. Conversations keep their own Private flag either way.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProjectVisibility>))]
public enum ProjectVisibility
{
    /// <summary>Every member of the workspace can open the project.</summary>
    Team,

    /// <summary>Only the project's explicit members, plus workspace admins.</summary>
    Private,
}

/// <summary>A member of a project (subset of workspace members).</summary>
public sealed record ProjectMember
{
    [JsonPropertyName("project_id")]
    public required string ProjectId { get; init; }

    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    [JsonPropertyName("role")]
    public required ProjectRole Role { get; init; }

    [JsonPropertyName("joined_at")]
    public DateTimeOffset JoinedAt { get; init; }
}

/// <summary>Role within a project.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProjectRole>))]
public enum ProjectRole
{
    Lead,
    Contributor,
    Viewer,
}

/// <summary>Aggregated token usage for a project.</summary>
public sealed record ProjectUsage
{
    [JsonPropertyName("total_input_tokens")]
    public long TotalInputTokens { get; init; }

    [JsonPropertyName("total_output_tokens")]
    public long TotalOutputTokens { get; init; }

    [JsonPropertyName("total_cost_usd")]
    public double TotalCostUsd { get; init; }

    [JsonPropertyName("session_count")]
    public int SessionCount { get; init; }
}

/// <summary>
/// Phase 149 — what deleting a project removes or moves, counted from the database, so the confirm step can say exactly
/// what will happen. Artifacts and generated documents live on disk and are counted by the artifact store, not here.
/// </summary>
public sealed record ProjectDeleteImpact
{
    /// <summary>Conversations (everyone's) that move to "No project". They are never deleted.</summary>
    [JsonPropertyName("conversations")]
    public int Conversations { get; init; }

    /// <summary>Of those, how many belong to someone other than the person asking.</summary>
    [JsonPropertyName("conversations_of_others")]
    public int ConversationsOfOthers { get; init; }

    /// <summary>Per-person folders inside the project, deleted with it.</summary>
    [JsonPropertyName("folders")]
    public int Folders { get; init; }

    /// <summary>Explicit members (the member list is deleted).</summary>
    [JsonPropertyName("members")]
    public int Members { get; init; }

    /// <summary>Project-scoped memory notes, deleted.</summary>
    [JsonPropertyName("memory_entries")]
    public int MemoryEntries { get; init; }
}
