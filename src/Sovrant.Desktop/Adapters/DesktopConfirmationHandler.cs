using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Desktop.Adapters;

/// <summary>
/// Desktop confirmation handler that shows tool calls inline in the chat
/// and waits for user approval when the permission policy requires it.
/// When no subscriber is attached (e.g. during background operations),
/// falls back to auto-approve for non-destructive tools and deny for destructive ones.
/// </summary>
public sealed class DesktopConfirmationHandler : IToolConfirmationHandler
{
    /// <summary>
    /// Raised when a tool needs user confirmation. The handler should call
    /// <see cref="ConfirmationRequest.Approve"/>, <see cref="ConfirmationRequest.ApproveForTurn"/>,
    /// or <see cref="ConfirmationRequest.Deny"/> to unblock the tool executor.
    /// </summary>
    public event Action<ConfirmationRequest>? ConfirmationRequested;

    public async Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct)
    {
        if (ConfirmationRequested is null)
        {
            // No UI subscriber — deny by default for safety.
            return ConfirmationDecision.Deny;
        }

        return await AskAsync(new ConfirmationRequest(toolName, input), ct);
    }

    /// <summary>Asks about a shell command, with the choices to remember the answer (Phase 161).</summary>
    public async Task<ConfirmationDecision> RequestCommandAsync(string toolName, JsonElement input, CommandApprovalOptions options, CancellationToken ct) =>
        ConfirmationRequested is null
            ? ConfirmationDecision.Deny
            : await AskAsync(new ConfirmationRequest(toolName, input) { Command = options }, ct);

    /// <summary>Asks about a folder on disk (Phase 161).</summary>
    public async Task<FolderAnswer> RequestFolderAsync(FolderRequest request, CancellationToken ct)
    {
        if (ConfirmationRequested is null)
            return FolderAnswer.Declined;

        var question = new ConfirmationRequest("Folder on disk", default) { Folder = request };
        return await AskAsync(question, ct) == ConfirmationDecision.Deny ? FolderAnswer.Declined : question.FolderAnswer;
    }

    /// <summary>Shows a plan and asks whether to run it (Phase 152).</summary>
    public async Task<PlanAnswer?> RequestPlanAsync(PlanRequest request, CancellationToken ct)
    {
        if (ConfirmationRequested is null)
            return null;

        var question = new ConfirmationRequest(PlanCardText.Title, default) { Plan = request };
        return await AskAsync(question, ct) == ConfirmationDecision.Deny ? PlanAnswer.Declined : question.PlanAnswer;
    }

    private async Task<ConfirmationDecision> AskAsync(ConfirmationRequest request, CancellationToken ct)
    {
        ConfirmationRequested?.Invoke(request);

        // Wait for the user to approve or deny.
        using var reg = ct.Register(() => request.Deny());
        return await request.Task;
    }
}

/// <summary>
/// Represents a pending tool confirmation request shown inline in the chat.
/// </summary>
public sealed class ConfirmationRequest
{
    private readonly TaskCompletionSource<ConfirmationDecision> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string ToolName { get; }
    public JsonElement Input { get; }

    /// <summary>What to offer for a shell command, when it is one.</summary>
    public CommandApprovalOptions? Command { get; init; }

    /// <summary>The question about a folder on disk, when it is one.</summary>
    public FolderRequest? Folder { get; init; }

    /// <summary>The plan to approve, when it is one.</summary>
    public PlanRequest? Plan { get; init; }

    internal PlanAnswer PlanAnswer { get; private set; } = PlanAnswer.Declined;
    internal FolderAnswer FolderAnswer { get; private set; } = FolderAnswer.Declined;
    public Task<ConfirmationDecision> Task => _tcs.Task;

    public ConfirmationRequest(string toolName, JsonElement input)
    {
        ToolName = toolName;
        Input = input;
    }

    /// <summary>Answers a question about a folder.</summary>
    public void AnswerFolder(FolderAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        FolderAnswer = answer;
        if (answer.Choice == FolderChoice.Decline) Deny();
        else Approve();
    }

    /// <summary>Answers a plan.</summary>
    public void AnswerPlan(PlanAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        PlanAnswer = answer;
        if (answer.Approved) Approve();
        else Deny();
    }

    public void Answer(ConfirmationDecision decision) => _tcs.TrySetResult(decision);
    public void Approve() => _tcs.TrySetResult(ConfirmationDecision.AllowOnce);
    public void ApproveForTurn() => _tcs.TrySetResult(ConfirmationDecision.AllowForTurn);
    public void Deny() => _tcs.TrySetResult(ConfirmationDecision.Deny);
}
