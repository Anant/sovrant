using System.Runtime.CompilerServices;
using System.Text.Json;
using AGUI.Abstractions;
using AGUI.Formatting;
using Sovrant.Api.Routing;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Middleware;
using Sovrant.Server.AgUi;
using Sovrant.Server.Auth;
using Sovrant.Server.Hubs;
using Sovrant.Server.ServerConfig;
using Sovrant.Server.Streaming;
using Sovrant.Tools;

namespace Sovrant.Server.Routes;

/// <summary>
/// Phase 163: <c>POST /v1/ag-ui</c>, for apps built on the open AG-UI standard. It runs the same turns as the chat
/// routes, under the same sign-in, ownership, limits and rules. Off unless an admin turns it on in Governance.
/// </summary>
/// <remarks>
/// Only the newest message is taken: the conversation is kept here, under the thread id. Tools, state and context
/// that the other app offers are ignored.
/// </remarks>
internal static class AgUiRoutes
{
    private const string Clarification = "sovrant:clarification:";

    public static void Map(WebApplication app) =>
        app.MapPost("/v1/ag-ui", HandleAsync).RequireRateLimiting("per-session");

    private static async Task<IResult> HandleAsync(
        HttpContext ctx,
        IWorkspaceSettingsStore settings,
        ISessionStore sessionStore,
        IRuntimeSessionPool sessionPool,
        ISmartRouter router,
        MutableServerConfig serverConfig,
        ToolRegistrar toolRegistrar,
        HubApprovals approvals,
        AgUiRuns runs,
        IChatFiles chatFiles,
        ILoggerFactory loggers,
        TurnModel turnModel,
        CancellationToken ct)
    {
        if (await settings.GetGlobalAsync(WorkspaceSettingsKeys.AgUiEnabled, ct).ConfigureAwait(false) != "true")
            return Results.NotFound();

        var userId = ctx.GetUserId();
        if (userId is null) return Results.Unauthorized();

        RunAgentInput? input;
        try
        {
            input = await JsonSerializer.DeserializeAsync(ctx.Request.Body, AGUIJsonSerializerContext.Default.RunAgentInput, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "The body is not an AG-UI run input." });
        }

        if (input is null || !InputValidation.IsValidSessionId(input.ThreadId) || string.IsNullOrWhiteSpace(input.RunId))
            return Results.BadRequest(new { error = "threadId and runId are required. threadId is 1-128 letters, digits, hyphens, underscores, dots or colons." });

        // The same answer as the chat routes: someone else's conversation does not exist.
        var threadId = input.ThreadId;
        if (!ctx.IsAdmin()
            && await sessionStore.GetOwnerAsync(IRuntimeSessionPool.PersistenceId(threadId), ct).ConfigureAwait(false) is { } owner
            && !string.Equals(owner, userId, StringComparison.Ordinal))
            return Results.NotFound(new { error = "Thread not found." });

        AgUiTurn? turn = null;
        string? message = null;
        if (input.Resume is { Count: > 0 } resume)
        {
            var held = runs.Take(userId, threadId);
            if (held?.Question is { } question && resume.FirstOrDefault(r => r.InterruptId == question.QuestionId) is { } answer)
            {
                turn = held;
                held.Question = null;
                approvals.Answer(held.ConnectionId, question.QuestionId, AnswerTo(question, answer));
            }
            else
            {
                if (held is not null) await held.StopAsync().ConfigureAwait(false);
                if (resume.FirstOrDefault(r => r.InterruptId.StartsWith(Clarification, StringComparison.Ordinal)) is not { } reply)
                    return Results.Conflict(new { error = "Nothing is waiting for that answer any more. Send the message again." });
                message = TextOf(reply.Payload, "answer");
            }
        }
        else
        {
            // A new message gives up on an unanswered question.
            if (runs.Take(userId, threadId) is { } abandoned) await abandoned.StopAsync().ConfigureAwait(false);
            message = input.Messages?.OfType<AGUIUserMessage>().LastOrDefault()?.Content is { } content ? TextOfMessage(content) : null;
        }

        if (turn is null)
        {
            if (string.IsNullOrWhiteSpace(message))
                return Results.BadRequest(new { error = "No user message found." });

            var files = FilesOf(input.ForwardedProperties);
            if (await ChatFileRoutes.CheckMessageFilesAsync(ctx, threadId, files, chatFiles, sessionStore, ct).ConfigureAwait(false) is { } fileProblem)
                return Results.BadRequest(new { error = fileProblem });

            toolRegistrar.RegisterAll();
            await router.InitializeAsync(ct).ConfigureAwait(false);
            if (serverConfig.PinnedProvider is { } pinned)
                await router.PinProviderAsync(pinned, ct).ConfigureAwait(false);

            var pooled = await sessionPool.GetOrCreateAsync(threadId, scopedRouterOverride: null, ownerUserId: userId, ct: ct).ConfigureAwait(false);
            turn = Start(pooled, message, files, userId, ctx.GetRole(), loggers.CreateLogger("Sovrant.Server.AgUi"),
                stop => turnModel.ApplyAsync(ctx, pooled.Config, threadId, requested: null, fromApp: false, stop));
        }

        SseWriter.SetSseHeaders(ctx.Response);
        var keep = false;
        try
        {
            await new SseEventStreamFormatter()
                .WriteAsync(EventsAsync(turn, threadId, input.RunId, () => keep = true, userId, runs, ct), ctx.Response.Body, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The app went away.
        }
        finally
        {
            if (!keep) await turn.StopAsync().ConfigureAwait(false);
        }

        return Results.Empty;
    }

    /// <summary>The <c>files</c> a client forwarded with its run: ids of files attached to the thread.</summary>
    private static List<string> FilesOf(JsonElement? forwarded) =>
        forwarded is { ValueKind: JsonValueKind.Object } properties
        && properties.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array
            ? [.. files.EnumerateArray().Select(f => f.ValueKind == JsonValueKind.String ? f.GetString()! : string.Empty)]
            : [];

    /// <summary>Runs one turn on its own, holding the conversation's lock until it ends.</summary>
    private static AgUiTurn Start(PooledSession pooled, string message, IReadOnlyList<string> files, string userId, string? role, ILogger logger,
        Func<CancellationToken, Task<string?>> setModel)
    {
#pragma warning disable CA2000 // See AgUiTurn.
        var turn = new AgUiTurn(new CancellationTokenSource());
#pragma warning restore CA2000
        var ct = turn.Stop.Token;
        turn.Completion = Task.Run(async () =>
        {
            try
            {
                await pooled.Lock.WaitAsync(ct).ConfigureAwait(false);
                var mode = pooled.Config.PermissionMode;
                try
                {
                    if (await setModel(ct).ConfigureAwait(false) is { } problem)
                    {
                        turn.Signals.Writer.TryWrite(new(new RuntimeEvent.RuntimeError(problem), null));
                        return;
                    }

                    // Another app is asked before anything changes, unless the conversation is set to plan only.
                    if (mode != PermissionMode.Plan) pooled.Config.PermissionMode = PermissionMode.Default;
                    using var asUser = AmbientPrincipal.Push(userId, role ?? "user");
                    using var session = SessionContext.Push(pooled.Config);
                    using var attached = TurnFiles.Begin(files);
                    using var questions = HubApprovals.BeginTurn(
                        turn.ConnectionId, q => turn.Signals.Writer.TryWrite(new(null, q)), ct, answersQuestions: true);
                    await foreach (var ev in pooled.Runtime.RunTurnAsync(message, ct).ConfigureAwait(false))
                    {
                        if (ev is RuntimeEvent.TurnComplete done) pooled.Config.AddTokens(done.InputTokens, done.OutputTokens);
                        turn.Signals.Writer.TryWrite(new(ev, null));
                    }
                }
                finally
                {
                    if (mode != PermissionMode.Plan) pooled.Config.PermissionMode = mode;
                    pooled.Lock.Release();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Stopped, or nobody answered in time.
            }
#pragma warning disable CA1031 // The app is told that the run failed; the details stay in the log.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                logger.LogError(ex, "Unhandled error in an AG-UI run");
                turn.Signals.Writer.TryWrite(new(new RuntimeEvent.RuntimeError("An internal error occurred."), null));
            }
            finally
            {
                turn.Signals.Writer.TryComplete();
            }
        }, CancellationToken.None);
        return turn;
    }

    /// <summary>The events of one run: up to the end of the turn, or up to its next question.</summary>
    private static async IAsyncEnumerable<BaseEvent> EventsAsync(
        AgUiTurn turn, string threadId, string runId, Action keep, string userId, AgUiRuns runs, [EnumeratorCancellation] CancellationToken ct)
    {
        var mapper = new AgUiMapper();
        yield return new RunStartedEvent { ThreadId = threadId, RunId = runId };

        string? clarification = null;
        await foreach (var signal in turn.Signals.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (signal.Question is { } question)
            {
                foreach (var ev in mapper.Close()) yield return ev;
                turn.Question = question;
                keep();
                await runs.HoldAsync(userId, threadId, turn).ConfigureAwait(false);
                yield return Paused(threadId, runId, Interrupt(question));
                yield break;
            }

            var runtime = signal.Event!;
            if (runtime.Failure is { } failure)
            {
                foreach (var ev in mapper.Close()) yield return ev;
                yield return new RunErrorEvent { Message = failure };
                yield break;
            }

            if (runtime is RuntimeEvent.ClarificationNeeded asked) clarification = asked.Question;
            foreach (var ev in mapper.Map(runtime)) yield return ev;
        }

        foreach (var ev in mapper.Close()) yield return ev;
        yield return clarification is null
            ? new RunFinishedEvent { ThreadId = threadId, RunId = runId, Outcome = new RunFinishedSuccessOutcome() }
            : Paused(threadId, runId, new AGUIInterrupt
            {
                Id = Clarification + Guid.NewGuid().ToString("N"),
                Reason = "sovrant:clarification",
                Message = clarification,
                ResponseSchema = Schema("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}"""),
            });
    }

    private static RunFinishedEvent Paused(string threadId, string runId, AGUIInterrupt interrupt) =>
        new() { ThreadId = threadId, RunId = runId, Outcome = new RunFinishedInterruptOutcome { Interrupts = [interrupt] } };

    private static AGUIInterrupt Interrupt(ApprovalQuestion question) => new()
    {
        Id = question.QuestionId,
        Reason = question.Prompt is not null ? "sovrant:question" : question.Plan is not null ? "sovrant:plan" : question.Folder is not null ? "sovrant:folder" : "sovrant:tool_approval",
        Message = question.Prompt ?? (question.Plan is { } plan ? "Approve this plan?\n" + string.Join('\n', plan.Steps.Select((s, i) => $"{i + 1}. {s}"))
            : question.Folder is { } folder ? $"Allow the folder {folder.Folder} in this conversation?"
            : question.Command is { } command ? $"Run this command? {command.Command}"
            : $"Allow {question.ToolName}? {question.Input?.GetRawText()}"),
        ResponseSchema = question.Prompt is not null
            ? Schema("""{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"]}""")
            : Schema("""{"type":"object","properties":{"approved":{"type":"boolean"}},"required":["approved"]}"""),
        ExpiresAt = (DateTimeOffset.UtcNow + AgUiRuns.Wait).ToString("O"),
    };

    /// <summary>What the person said. Anything but a clear yes is a no, and a yes is for this once.</summary>
    internal static ApprovalAnswer AnswerTo(ApprovalQuestion question, AGUIResume resume)
    {
        if (question.Prompt is not null)
        {
            return string.Equals(resume.Status, ResumeStatus.Resolved, StringComparison.Ordinal) && TextOf(resume.Payload, "answer") is { } text
                ? new(ConfirmationDecision.AllowOnce, Text: text)
                : ApprovalAnswer.Denied;
        }

        var approved = string.Equals(resume.Status, ResumeStatus.Resolved, StringComparison.Ordinal)
            && resume.Payload is { ValueKind: JsonValueKind.Object } payload
            && payload.TryGetProperty("approved", out var yes) && yes.ValueKind == JsonValueKind.True;
        if (!approved)
            return new(ConfirmationDecision.Deny, question.Folder is null ? null : FolderAnswer.Declined, question.Plan is null ? null : PlanAnswer.Declined);

        return new(
            ConfirmationDecision.AllowOnce,
            question.Folder is { } folder ? new FolderAnswer(FolderChoice.AllowForChat, folder.SuggestedFolder) : null,
            question.Plan is { } plan ? new PlanAnswer(true, plan.Steps) : null);
    }

    /// <summary>The words of a message. Pictures and files sent along are ignored.</summary>
    private static string TextOfMessage(AGUIContent content) =>
        content.IsText ? content.ToString() ?? string.Empty : string.Join('\n', content.OfType<AGUITextInputContent>().Select(t => t.Text));

    private static string? TextOf(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString()
            : null;

    private static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
