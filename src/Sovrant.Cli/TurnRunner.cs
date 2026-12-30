using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Auth;
using Sovrant.Api.Routing;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Logging;
using Sovrant.Cli;
using Sovrant.Commands;
using Sovrant.Runtime;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;
using Sovrant.Agents;
using Sovrant.Tools;
using Sovrant.Tools.Extended;
using Sovrant.Mcp;
using Microsoft.Extensions.Hosting;
using Spectre.Console;
using System.CommandLine;
using System.Text.Json;

namespace Sovrant.Cli;

#pragma warning disable CA1303 // a terminal program writes literal text and control codes

/// <summary>Runs conversation turns for the REPL and CI modes, and prints router status.</summary>
internal static class TurnRunner
{
    /// <param name="runtime">The conversation.</param>
    /// <param name="dispatcher">The slash commands.</param>
    /// <param name="ownerUserId">Who the commands act for.</param>
    /// <param name="ct">Ends the session.</param>
    /// <param name="newConversation">Makes /clear switch conversations, for a runtime that can't reset itself.</param>
    internal static async Task RunReplAsync(IConversationRuntime runtime, SlashCommandDispatcher dispatcher, string? ownerUserId, CancellationToken ct,
        Func<Task<IConversationRuntime>>? newConversation = null, bool noStream = false, TokenUsageTracker? usage = null,
        string? inUse = null)
    {
        StartupBanner.Render(runtime.SessionId);
        if (inUse is not null)
            AnsiConsole.MarkupLine($"  {Markup.Escape(inUse)}");
        AnsiConsole.MarkupLine("  Type [grey]/help[/] for commands, [grey]/exit[/] to quit.");
        AnsiConsole.WriteLine();

        // Use a solid (non-blinking) block cursor for the entire session.
        Console.Write("\x1b[2 q");

        // Gather slash command names for autocomplete.
        var commandNames = dispatcher.Commands.Select(c => c.Name).ToList();

        while (!ct.IsCancellationRequested)
        {
            var input = SovrantInputReader.ReadLine(commandNames, ct);
            if (input.EndOfInput)
                break;

            if (input.WasCancelled)
            {
                if (ct.IsCancellationRequested)
                    break;
                // Escape at the prompt — just redraw.
                continue;
            }

            var line = input.Text.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            // Echo the user's input with a blank line before the response.
            AnsiConsole.MarkupLine($"[bold cyan]{Markup.Escape(Environment.UserName)}:[/] {Markup.Escape(line.Contains('\n', StringComparison.Ordinal) ? line[..line.IndexOf('\n', StringComparison.Ordinal)] + "..." : line)}");
            AnsiConsole.WriteLine();

            try
            {
                // Try to dispatch as a slash command first.
                var cmdResult = await dispatcher.TryDispatchAsync(line, ownerUserId, ct).ConfigureAwait(false);
                if (cmdResult is not null)
                {
                    if (cmdResult.ShouldExit)
                        break;
                    if (cmdResult.ShouldClearHistory)
                    {
                        if (newConversation is null)
                            runtime.Reset();
                        else
                            runtime = await newConversation().ConfigureAwait(false);
                        AnsiConsole.Clear();
                    }
                    if (cmdResult.Output is not null)
                    {
                        AnsiConsole.WriteLine(cmdResult.Output);
                        AnsiConsole.Write(new Rule().RuleStyle("grey dim"));
                    }
                    if (cmdResult.InjectAsUserMessage is not null)
                        await RunTurnWithCancelAsync(runtime, cmdResult.InjectAsUserMessage, ct, noStream, usage).ConfigureAwait(false);
                    continue;
                }

                // Otherwise send to the LLM.
                await RunTurnWithCancelAsync(runtime, line, ct, noStream, usage).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                AnsiConsole.MarkupLine($"[red bold]Error:[/] [red]{Markup.Escape(ex.Message)}[/]");
            }
        }

        // Ensure the cursor is on a clean line after the input box is cleared,
        // then restore the default cursor shape so the shell prompt renders correctly.
        Console.WriteLine();
        Console.Write("\x1b[0 q");
    }

    internal static async Task RunTurnWithCancelAsync(IConversationRuntime runtime, string message, CancellationToken outerCt,
        bool noStream = false, TokenUsageTracker? usage = null)
    {
        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        using var escMonitor = new EscapeKeyMonitor(turnCts);
        using var spinner = new ThinkingSpinner();

        // Show a read-only input box so the user knows they can press Escape.
        // Render before the spinner so the cursor is positioned in the content
        // area above the box — the spinner's \r writes stay above the box.
        SovrantInputReader.RenderProcessingBox();

        spinner.Start();
        if (!Console.IsInputRedirected)
            escMonitor.Start();

        var firstToken = true;

        try
        {
            var events = runtime.RunTurnAsync(message, turnCts.Token);
            if (noStream)
                events = ReplyBuffer.JoinText(events, turnCts.Token);
            await foreach (var ev in events.ConfigureAwait(false))
            {
                switch (ev)
                {
                    case RuntimeEvent.TextChunk { Text: var text }:
                        if (firstToken)
                        {
                            SovrantInputReader.ClearProcessingBox();
                            await spinner.StopAsync().ConfigureAwait(false);
                            AnsiConsole.MarkupLine("[bold teal]Sovrant:[/]");
                            firstToken = false;
                        }
                        WriteReplyText(text);
                        break;

                    case RuntimeEvent.ToolUseRequested { ToolName: var toolName, Input: var input }:
                        if (firstToken)
                        {
                            SovrantInputReader.ClearProcessingBox();
                            await spinner.StopAsync().ConfigureAwait(false);
                            firstToken = false;
                        }
                        AnsiConsole.MarkupLine($"\n  [blue bold]\u2699 {Markup.Escape(toolName)}[/]");
                        if (DiffRenderer.IsFileModifyTool(toolName))
                            DiffRenderer.RenderToolInput(toolName, input);
                        break;

                    case RuntimeEvent.ToolResult { ToolName: var toolName, Content: var content, IsError: var isErr }:
                        if (isErr)
                            AnsiConsole.MarkupLine($"  [red dim]\u2717 {Markup.Escape(toolName)}: {Markup.Escape(Truncate(content, 200))}[/]");
                        else
                            AnsiConsole.MarkupLine($"  [grey dim]\u2713 {Markup.Escape(toolName)}[/]");
                        break;

                    case RuntimeEvent.PermissionDenied { ToolName: var toolName, Reason: var reason }:
                        AnsiConsole.MarkupLine($"  [yellow]\u26a0 {Markup.Escape(toolName)}: {Markup.Escape(reason)}[/]");
                        break;

                    case RuntimeEvent.TurnComplete { InputTokens: var inTok, OutputTokens: var outTok }:
                        usage?.Record(inTok, outTok);
                        var elapsed = spinner.Elapsed;
                        var elapsedStr = elapsed.TotalMinutes >= 1
                            ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s"
                            : $"{elapsed.TotalSeconds:F1}s";
                        AnsiConsole.MarkupLine($"\n[grey dim]({inTok}\u2191 {outTok}\u2193 tokens \u00b7 {elapsedStr})[/]");
                        AnsiConsole.Write(new Rule().RuleStyle("grey dim"));
                        break;

                    case RuntimeEvent.TurnCost { EstimatedUsd: var usd, Source: var source }:
                        usage?.RecordCost(usd);
                        if (usd is not null)
                            AnsiConsole.MarkupLine($"[grey dim]  \U0001F4B2 ~${usd:F4} ({Markup.Escape(source)})[/]");
                        break;

                    case { Failure: { } msg }:
                        if (firstToken)
                        {
                            SovrantInputReader.ClearProcessingBox();
                            await spinner.StopAsync().ConfigureAwait(false);
                            firstToken = false;
                        }
                        AnsiConsole.MarkupLine($"[red bold]Error:[/] [red]{Markup.Escape(msg)}[/]");
                        break;

                    // ── Phase 59 events ─────────────────────────────────────
                    case RuntimeEvent.ClarificationNeeded { Question: var question }:
                        if (firstToken)
                        {
                            SovrantInputReader.ClearProcessingBox();
                            await spinner.StopAsync().ConfigureAwait(false);
                            firstToken = false;
                        }
                        AnsiConsole.MarkupLine($"\n[yellow bold]\u2753 Clarification needed:[/] [yellow]{Markup.Escape(question)}[/]");
                        break;

                    case RuntimeEvent.PlanPresented { FormattedPlan: var plan, RequiresApproval: var needsApproval }:
                        if (firstToken)
                        {
                            SovrantInputReader.ClearProcessingBox();
                            await spinner.StopAsync().ConfigureAwait(false);
                            firstToken = false;
                        }
                        AnsiConsole.MarkupLine("\n[bold teal]\U0001F4CB Plan:[/]");
                        AnsiConsole.Write(new Panel(Markup.Escape(plan)).BorderColor(Color.Teal).Padding(1, 0));
                        if (needsApproval)
                            AnsiConsole.MarkupLine("[yellow]This plan requires approval before execution.[/]");
                        break;

                    case RuntimeEvent.StepProgress { Current: var current, Total: var total, Intent: var intent, Status: var status }:
                        var icon = status == "completed" ? "\u2713" : status == "failed" ? "\u2717" : "\u25B6";
                        var color = status == "completed" ? "green" : status == "failed" ? "red" : "blue";
                        AnsiConsole.MarkupLine($"  [{color}]{icon} Step {current}/{total}: {Markup.Escape(intent)} [{status}][/{color}]");
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (turnCts.IsCancellationRequested && !outerCt.IsCancellationRequested)
        {
            SovrantInputReader.ClearProcessingBox();
            await spinner.StopAsync().ConfigureAwait(false);
            AnsiConsole.MarkupLine("[yellow][[Cancelled]][/]");
        }
        finally
        {
            await escMonitor.StopAsync().ConfigureAwait(false);
            if (firstToken)
            {
                SovrantInputReader.ClearProcessingBox();
                await spinner.StopAsync().ConfigureAwait(false);
            }
        }
    }

    internal static async Task<int> RunTurnAsync(IConversationRuntime runtime, string message, CancellationToken ct, bool noStream = false)
    {
        using var spinner = new ThinkingSpinner();
        spinner.Start();
        var firstToken = true;
        var exitCode = 0;

        var events = runtime.RunTurnAsync(message, ct);
        if (noStream)
            events = ReplyBuffer.JoinText(events, ct);
        await foreach (var ev in events.ConfigureAwait(false))
        {
            switch (ev)
            {
                case RuntimeEvent.TextChunk { Text: var text }:
                    if (firstToken)
                    {
                        await spinner.StopAsync().ConfigureAwait(false);
                        AnsiConsole.MarkupLine("[bold teal]Sovrant:[/]");
                        firstToken = false;
                    }
                    WriteReplyText(text);
                    break;

                case RuntimeEvent.ToolUseRequested { ToolName: var toolName, Input: var input }:
                    if (firstToken)
                    {
                        await spinner.StopAsync().ConfigureAwait(false);
                        firstToken = false;
                    }
                    AnsiConsole.MarkupLine($"\n  [blue bold]\u2699 {Markup.Escape(toolName)}[/]");
                    if (DiffRenderer.IsFileModifyTool(toolName))
                        DiffRenderer.RenderToolInput(toolName, input);
                    break;

                case RuntimeEvent.ToolResult { ToolName: var toolName, Content: var content, IsError: var isErr }:
                    if (isErr)
                        AnsiConsole.MarkupLine($"  [red dim]\u2717 {Markup.Escape(toolName)}: {Markup.Escape(Truncate(content, 200))}[/]");
                    else
                        AnsiConsole.MarkupLine($"  [grey dim]\u2713 {Markup.Escape(toolName)}[/]");
                    break;

                case RuntimeEvent.PermissionDenied { ToolName: var toolName, Reason: var reason }:
                    AnsiConsole.MarkupLine($"  [yellow]\u26a0 {Markup.Escape(toolName)}: {Markup.Escape(reason)}[/]");
                    break;

                case RuntimeEvent.TurnComplete { InputTokens: var inTok, OutputTokens: var outTok }:
                    var el = spinner.Elapsed;
                    var elStr = el.TotalMinutes >= 1 ? $"{(int)el.TotalMinutes}m {el.Seconds}s" : $"{el.TotalSeconds:F1}s";
                    AnsiConsole.MarkupLine($"\n[grey dim]({inTok}\u2191 {outTok}\u2193 tokens \u00b7 {elStr})[/]");
                    break;

                case RuntimeEvent.TurnCost { EstimatedUsd: var usd, Source: var source }:
                    if (usd is not null)
                        AnsiConsole.MarkupLine($"[grey dim]  \U0001F4B2 ~${usd:F4} ({Markup.Escape(source)})[/]");
                    break;

                case { Failure: { } msg }:
                    if (firstToken)
                    {
                        await spinner.StopAsync().ConfigureAwait(false);
                        firstToken = false;
                    }
                    AnsiConsole.MarkupLine($"[red bold]Error:[/] [red]{Markup.Escape(msg)}[/]");
                    exitCode = 1;
                    break;

                // ── Phase 59 events ─────────────────────────────────────────
                case RuntimeEvent.ClarificationNeeded { Question: var question }:
                    if (firstToken) { await spinner.StopAsync().ConfigureAwait(false); firstToken = false; }
                    AnsiConsole.MarkupLine($"\n[yellow bold]\u2753 Clarification needed:[/] [yellow]{Markup.Escape(question)}[/]");
                    break;

                case RuntimeEvent.PlanPresented { FormattedPlan: var plan, RequiresApproval: var needsApproval }:
                    if (firstToken) { await spinner.StopAsync().ConfigureAwait(false); firstToken = false; }
                    AnsiConsole.MarkupLine("\n[bold teal]\U0001F4CB Plan:[/]");
                    AnsiConsole.Write(new Panel(Markup.Escape(plan)).BorderColor(Color.Teal).Padding(1, 0));
                    if (needsApproval)
                        AnsiConsole.MarkupLine("[yellow]This plan requires approval before execution.[/]");
                    break;

                case RuntimeEvent.StepProgress { Current: var current, Total: var total, Intent: var intent, Status: var status }:
                    var progressIcon = status == "completed" ? "\u2713" : status == "failed" ? "\u2717" : "\u25B6";
                    var progressColor = status == "completed" ? "green" : status == "failed" ? "red" : "blue";
                    AnsiConsole.MarkupLine($"  [{progressColor}]{progressIcon} Step {current}/{total}: {Markup.Escape(intent)} [{status}][/{progressColor}]");
                    break;
            }
        }

        return exitCode;
    }

    // Spectre's Write(string) reads its argument as a format string, so a brace in a reply would throw.
    internal static void WriteReplyText(string text) => AnsiConsole.Write(System.Globalization.CultureInfo.InvariantCulture, "{0}", text);

    internal static string Truncate(string text, int maxLen) =>
        text.Length > maxLen ? string.Concat(text.AsSpan(0, maxLen), "...") : text;

    internal static async Task<int> RunCiTurnAsync(IConversationRuntime runtime, string message, CancellationToken ct)
    {
        var textChunks = new System.Text.StringBuilder();
        var toolCalls = new List<CiToolCallResult>();
        var errors = new List<string>();
        int inputTokens = 0;
        int outputTokens = 0;
        decimal? estimatedUsd = null;
        string? costSource = null;
        string? clarification = null;
        CiPlanInfo? presentedPlan = null;
        var stepProgress = new List<CiStepProgress>();

        await foreach (var ev in runtime.RunTurnAsync(message, ct).ConfigureAwait(false))
        {
            switch (ev)
            {
                case RuntimeEvent.TextChunk { Text: var text }:
                    textChunks.Append(text);
                    break;

                case RuntimeEvent.ToolUseRequested { ToolName: var toolName, ToolUseId: var id }:
                    toolCalls.Add(new CiToolCallResult(id, toolName, null, false));
                    break;

                case RuntimeEvent.ToolResult { ToolUseId: var id, ToolName: var toolName, Content: var content, IsError: var isErr }:
                    toolCalls.Add(new CiToolCallResult(id, toolName, content, isErr));
                    if (isErr)
                        errors.Add($"{toolName}: {content}");
                    break;

                case RuntimeEvent.PermissionDenied { ToolName: var toolName, Reason: var reason }:
                    errors.Add($"permission_denied: {toolName}: {reason}");
                    break;

                case RuntimeEvent.TurnComplete { InputTokens: var inTok, OutputTokens: var outTok }:
                    inputTokens = inTok;
                    outputTokens = outTok;
                    break;

                case RuntimeEvent.TurnCost { EstimatedUsd: var usd, Source: var source }:
                    estimatedUsd = usd;
                    costSource = source;
                    break;

                case { Failure: { } msg }:
                    errors.Add(msg);
                    break;

                // Phase 59 events — captured in CI output metadata.
                case RuntimeEvent.ClarificationNeeded { Question: var question }:
                    clarification = question;
                    break;

                case RuntimeEvent.PlanPresented { PlanId: var planId, FormattedPlan: var plan, RequiresApproval: var needsApproval }:
                    presentedPlan = new CiPlanInfo(planId, plan, needsApproval);
                    break;

                case RuntimeEvent.StepProgress { Current: var current, Total: var total, Intent: var intent, Status: var status }:
                    stepProgress.Add(new CiStepProgress(current, total, intent, status));
                    break;
            }
        }

        var result = new CiOutput(
            success: errors.Count == 0,
            text: textChunks.ToString(),
            tool_calls: toolCalls,
            errors: errors,
            input_tokens: inputTokens,
            output_tokens: outputTokens,
            estimated_usd: estimatedUsd,
            cost_source: costSource,
            clarification: clarification,
            plan: presentedPlan,
            step_progress: stepProgress.Count > 0 ? stepProgress : null);

        var json = JsonSerializer.Serialize(result, CiJsonOptions.Instance);
        Console.WriteLine(json);

        return errors.Count == 0 ? 0 : 1;
    }

    internal static void PrintStatus(IReadOnlyList<ProviderStatus> statuses)
    {
        if (statuses.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]No providers configured.[/]");
            return;
        }

        var table = new Table();
        table.AddColumn("Provider");
        table.AddColumn("Healthy");
        table.AddColumn("Latency");
        table.AddColumn("Requests");
        table.AddColumn("Errors");
        table.AddColumn("Score");

        foreach (var s in statuses)
        {
            var healthy = s.Healthy ? "[green]yes[/]" : "[red]NO[/]";
            var latency = s.RequestCount > 0
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{s.LatencyMs:F0}ms")
                : "—";
            table.AddRow(
                Markup.Escape(s.Name),
                healthy,
                latency,
                s.RequestCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                s.ErrorCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Markup.Escape(s.Score));
        }

        AnsiConsole.Write(table);
    }

    internal static void PrintStatusJson(IReadOnlyList<ProviderStatus> statuses)
    {
        var rows = statuses.Select(s => new
        {
            name = s.Name,
            healthy = s.Healthy,
            latency_ms = s.RequestCount > 0 ? (double?)s.LatencyMs : null,
            request_count = s.RequestCount,
            error_count = s.ErrorCount,
            score = s.Score,
        }).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(rows, CiJsonOptions.Instance));
    }
}
