using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Client.Remote;

/// <summary>Puts something the server asked to the person at this app, the way a question from this computer is put.</summary>
internal static class AskAnswering
{
    internal static async Task<ApprovalAnswer> AnswerAsync(this IToolConfirmationHandler person, ApprovalQuestion question, CancellationToken ct)
    {
        if (question.Folder is { } folder)
        {
            var chosen = await person.RequestFolderAsync(folder, ct);
            return new(chosen.Choice == FolderChoice.Decline ? ConfirmationDecision.Deny : ConfirmationDecision.AllowOnce, chosen);
        }

        if (question.Plan is { } plan)
        {
            var chosen = await person.RequestPlanAsync(plan, ct) ?? PlanAnswer.Declined;
            return new(chosen.Approved ? ConfirmationDecision.AllowOnce : ConfirmationDecision.Deny, Plan: chosen);
        }

        // These apps have no card for the agent's own question: it goes on without an answer.
        if (question.Prompt is not null)
            return ApprovalAnswer.Denied;

        var input = question.Input ?? default;
        return new(question.Command is { } command
            ? await person.RequestCommandAsync(question.ToolName, input, command, ct)
            : await person.RequestConfirmationAsync(question.ToolName, input, ct));
    }
}
