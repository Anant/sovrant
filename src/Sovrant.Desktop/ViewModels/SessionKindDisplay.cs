using Sovrant.Api.Ui;
using Sovrant.Runtime.Session;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 154 - how each kind of conversation looks everywhere it is listed: the rail, the project Sessions tab and Home &gt; Activity.
/// One icon set, one label set and one run-status vocabulary, defined once (Web has the same in <c>SessionKindDisplay</c>).
/// </summary>
public static class SessionKindDisplay
{
    /// <summary>The icon for a conversation kind; plain chats get the chat bubble.</summary>
    public static string Icon(string kind) => kind switch
    {
        "agent" => IconNames.Agents,
        "team" or "swarm" => IconNames.Orchestration,
        "workflow" => IconNames.Workflow,
        _ => IconNames.Chat,
    };

    /// <summary>The words for a conversation kind, e.g. "Team run".</summary>
    public static string Label(string kind) => kind switch
    {
        "agent" => "Agent run",
        "team" => "Team run",
        "swarm" => "Swarm run",
        "workflow" => "Workflow run",
        "webhook" => "Webhook",
        _ => "Chat",
    };

    /// <summary>The words for a run status, e.g. "Needs review".</summary>
    public static string StatusLabel(string status) => status switch
    {
        SessionRunStatus.Running => "Running",
        SessionRunStatus.Waiting => "Needs review",
        SessionRunStatus.Done => "Done",
        SessionRunStatus.Failed => "Failed",
        SessionRunStatus.Cancelled => "Cancelled",
        _ => status,
    };
}
