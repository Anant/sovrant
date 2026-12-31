using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Folders;

namespace Sovrant.Runtime.Permissions;

/// <summary>A question for the person, sent to an app that is connected to a server (Phase 161).</summary>
/// <param name="QuestionId">Names it when answering.</param>
/// <param name="ToolName">The tool that wants to run.</param>
/// <param name="Input">What the tool would run with. Absent for a question about a folder.</param>
/// <param name="Command">What to offer for a shell command, when it is one.</param>
/// <param name="Folder">The question about a folder on disk, when it is one.</param>
/// <param name="Plan">The plan to approve, when it is one.</param>
/// <param name="Prompt">The agent's own question, when it is one. It is answered in words.</param>
public sealed record ApprovalQuestion(
    [property: JsonPropertyName("question_id")] string QuestionId,
    [property: JsonPropertyName("tool_name")] string ToolName,
    [property: JsonPropertyName("input")] JsonElement? Input,
    [property: JsonPropertyName("command")] CommandApprovalOptions? Command,
    [property: JsonPropertyName("folder")] FolderRequest? Folder,
    [property: JsonPropertyName("plan")] PlanRequest? Plan = null,
    [property: JsonPropertyName("prompt")] string? Prompt = null);

/// <summary>The person's answer to an <see cref="ApprovalQuestion"/>. An answer that was not on offer is not remembered.</summary>
/// <param name="Decision">Whether the tool may run, and for how long that holds.</param>
/// <param name="Folder">The answer to a question about a folder.</param>
/// <param name="Plan">The answer to a plan.</param>
/// <param name="Text">The answer to the agent's own question.</param>
public sealed record ApprovalAnswer(
    [property: JsonPropertyName("decision"), JsonConverter(typeof(JsonStringEnumConverter<ConfirmationDecision>))] ConfirmationDecision Decision,
    [property: JsonPropertyName("folder")] FolderAnswer? Folder = null,
    [property: JsonPropertyName("plan")] PlanAnswer? Plan = null,
    [property: JsonPropertyName("answer")] string? Text = null)
{
    /// <summary>The person said no, or there was nobody to ask.</summary>
    public static ApprovalAnswer Denied { get; } = new(ConfirmationDecision.Deny);
}
