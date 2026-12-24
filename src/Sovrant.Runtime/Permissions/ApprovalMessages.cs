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
public sealed record ApprovalQuestion(
    [property: JsonPropertyName("question_id")] string QuestionId,
    [property: JsonPropertyName("tool_name")] string ToolName,
    [property: JsonPropertyName("input")] JsonElement? Input,
    [property: JsonPropertyName("command")] CommandApprovalOptions? Command,
    [property: JsonPropertyName("folder")] FolderRequest? Folder);

/// <summary>The person's answer to an <see cref="ApprovalQuestion"/>. An answer that was not on offer is not remembered.</summary>
/// <param name="Decision">Whether the tool may run, and for how long that holds.</param>
/// <param name="Folder">The answer to a question about a folder.</param>
public sealed record ApprovalAnswer(
    [property: JsonPropertyName("decision"), JsonConverter(typeof(JsonStringEnumConverter<ConfirmationDecision>))] ConfirmationDecision Decision,
    [property: JsonPropertyName("folder")] FolderAnswer? Folder = null)
{
    /// <summary>The person said no, or there was nobody to ask.</summary>
    public static ApprovalAnswer Denied { get; } = new(ConfirmationDecision.Deny);
}
