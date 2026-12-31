using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Tools;

namespace Sovrant.Runtime.Folders;

/// <summary>What the conversation's folders say about a tool call.</summary>
/// <param name="Input">The input to run the tool with; the person may have chosen another place for a new file.</param>
internal sealed record FolderGateResult(JsonElement Input)
{
    /// <summary>Why the call is refused, or null.</summary>
    internal string? Refusal { get; init; }

    /// <summary>Whether the person has to be asked. Only when asking was not allowed.</summary>
    internal bool MustAsk { get; init; }

    /// <summary>Whether the person just approved this very call, so it needs no second question.</summary>
    internal bool Approved { get; init; }

    /// <summary>Where the file went instead, for the agent.</summary>
    internal string? SavedAs { get; init; }

    /// <summary>What the tool may search, or null for no limit.</summary>
    internal FolderScope? Scope { get; init; }
}

/// <summary>
/// Holds a tool call to the folders of its conversation (Phase 161, part A). Runs after governance, so the
/// admin's limit always comes first and nothing here can widen it.
/// </summary>
internal sealed class FolderGate(
    IFolderService folders, IProjectService projects, IToolConfirmationHandler person, CommandLineWriteLimit? limit = null)
{
    // One question at a time per conversation: the answer to the first often settles the next.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _asking = new(StringComparer.Ordinal);

    internal async Task<FolderGateResult> CheckAsync(string toolName, JsonElement input, bool mayAsk, CancellationToken ct)
    {
        var text = input.ValueKind == JsonValueKind.Undefined ? null : input.ToString();
        var paths = ToolPaths.Of(toolName, text).Where(p => !DefaultToolExecutor.IsOffloadedOutput(p.Path)).ToList();
        if (paths.Count == 0)
            return new(input);
        if (OutsideLimit(toolName, paths) is { } outside)
            return Refuse(input, outside);

        // A sub-agent works under the conversation that started it.
        var sessionId = SessionContext.Current?.SessionId ?? TurnContext.Current?.SessionId;
        var userId = SessionContext.Current?.OwnerUserId ?? TurnContext.Current?.OwnerUserId ?? AmbientPrincipal.Current?.UserId;
        var chat = await folders.GetForChatAsync(userId, sessionId, ct).ConfigureAwait(false);
        if (!chat.AsksFirst)
            return new(input);

        userId = chat.UserId;
        var scope = new FolderScope(chat.All);
        if (paths.TrueForAll(p => scope.Contains(p.Path)))
            return HeldElsewhere(paths, chat, sessionId) is { } busy ? Refuse(input, busy) : new(input) { Scope = scope };
        // On a shared server nobody is asked: only an admin changes which folders are used (Phase 167).
        if (folders.ServerManaged)
            return Refuse(input, OutsideServerFolders(toolName, paths.First(p => !scope.Contains(p.Path)).Path));
        if (!mayAsk)
            return new(input) { MustAsk = true };

        var gate = _asking.GetOrAdd(sessionId ?? userId ?? string.Empty, _ => new SemaphoreSlim(1, 1));
        // Waiting for the person doesn't use up the reply's own timeout (Phase 145 A8.1).
        using var pause = RunDeadline.Current?.PauseForApproval();
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await AskAsync(toolName, input, text, paths, userId, sessionId, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Why <see cref="CommandLineWriteLimit"/> refuses the call, or null.</summary>
    private string? OutsideLimit(string toolName, List<ToolPath> paths)
    {
        if (limit is null)
            return null;
        var scope = new FolderScope([limit.Folder]);
        // A command, or the checks Verify runs, can change whatever it names. A file tool says whether it writes.
        var runs = ToolPaths.IsShellTool(toolName) || string.Equals(toolName, "Verify", StringComparison.OrdinalIgnoreCase);
        foreach (var path in paths.Where(p => runs || p.Writes))
        {
            var full = FolderPath.IsAbsolute(path.Path) ? path.Path : Path.GetFullPath(path.Path, limit.Folder);
            if (!scope.Contains(full))
                return $"'{path.Path}' is outside '{limit.Folder}', the folder Sovrant was started in, so the call was not run.";
        }

        return null;
    }

    private static string OutsideServerFolders(string toolName, string path) =>
        $"'{path}' is not in a folder this conversation may use. Only an admin can change which folders are used, in Governance."
        + (IsNewFile(toolName, path) ? " Create the file as an artifact instead." : string.Empty);

    /// <summary>Why a change must wait: another conversation is changing the same folder. Null when it may go on.</summary>
    private string? HeldElsewhere(List<ToolPath> paths, ChatFolders chat, string? sessionId)
    {
        if (!folders.ServerManaged || string.IsNullOrEmpty(sessionId))
            return null;
        foreach (var path in paths.Where(p => p.Writes))
        {
            var folder = chat.All.FirstOrDefault(f => new FolderScope([f]).Contains(path.Path));
            if (folder is not null && !folders.TryHold(sessionId, folder))
            {
                return FolderWording.FolderBusy(folder);
            }
        }

        return null;
    }

    private async Task<FolderGateResult> AskAsync(
        string toolName, JsonElement input, string? text, List<ToolPath> paths, string? userId, string? sessionId, CancellationToken ct)
    {
        var chat = await folders.GetForChatAsync(userId, sessionId, ct).ConfigureAwait(false);
        var project = chat.ProjectId is null ? null : await projects.GetAsync(chat.ProjectId, ct).ConfigureAwait(false);
        var canKeep = userId is not null
            && await folders.CanEditAsync(chat.Owner, chat.ProjectId ?? userId, userId, ct).ConfigureAwait(false);
        var command = ToolPaths.IsShellTool(toolName) && text is not null ? ToolPaths.GetCommandText(text) ?? text : null;

        var suggested = await folders.SuggestAsync(project?.Name, ct).ConfigureAwait(false);
        FolderRequest NewRequest(FolderQuestion question, ToolPath path, string folder) =>
            new(question, path.Path, folder, path.Writes, command, project?.Name, canKeep, suggested);

        var asked = false;
        foreach (var path in paths)
        {
            var scope = new FolderScope(chat.All);
            if (scope.Contains(path.Path))
                continue;
            if (FolderOf(path.Path) is not { } folder)
                return Refuse(input, $"'{path.Path}' cannot be followed to a real place.");

            if (chat.All.Count == 0 && IsNewFile(toolName, path.Path))
                return await AskWhereToSaveAsync(input, NewRequest(FolderQuestion.WhereToSave, path, folder), chat, userId, sessionId, ct).ConfigureAwait(false);

            if (await folders.GetProblemAsync(folder, ct).ConfigureAwait(false) is { } problem)
                return Refuse(input, $"'{path.Path}' is not in a folder this conversation may use, and it cannot be allowed from here. {problem}");

            var answer = await person.RequestFolderAsync(NewRequest(FolderQuestion.UseFolder, path, folder), ct).ConfigureAwait(false);
            if (answer.Choice == FolderChoice.Decline)
                return Refuse(input, $"The folder '{folder}' is not allowed in this conversation, and the person did not allow it. " + Fix(chat));
            if (await AllowAsync(answer.Choice, folder, chat, canKeep, userId, sessionId, ct).ConfigureAwait(false) is { } refused)
                return Refuse(input, refused);

            asked = true;
            chat = await folders.GetForChatAsync(userId, sessionId, ct).ConfigureAwait(false);
        }

        // The card shows the whole file operation. A command does more than touch a folder, so it still asks.
        return new(input) { Approved = asked && command is null, Scope = new FolderScope(chat.All) };
    }

    private async Task<FolderGateResult> AskWhereToSaveAsync(
        JsonElement input, FolderRequest request, ChatFolders chat, string? userId, string? sessionId, CancellationToken ct)
    {
        var answer = await person.RequestFolderAsync(request, ct).ConfigureAwait(false);
        if (answer.Choice == FolderChoice.Decline || string.IsNullOrWhiteSpace(answer.Folder))
            return Refuse(input, "The person did not choose a folder to save in, so no file was saved. " + Fix(chat));
        if (await AllowAsync(answer.Choice, answer.Folder, chat, request.CanKeep, userId, sessionId, ct).ConfigureAwait(false) is { } refused)
            return Refuse(input, refused);

        var folder = FolderPath.ExpandHome(answer.Folder.Trim());
        var target = Path.Combine(folder, Path.GetFileName(request.Path));
        var changed = JsonNode.Parse(input.GetRawText())!.AsObject();
        changed["file_path"] = target;
        return new(JsonSerializer.SerializeToElement(changed))
        {
            Approved = true,
            SavedAs = target == request.Path ? null : target,
            Scope = new FolderScope([folder]),
        };
    }

    private async Task<string?> AllowAsync(
        FolderChoice choice, string folder, ChatFolders chat, bool canKeep, string? userId, string? sessionId, CancellationToken ct)
    {
        if (choice == FolderChoice.AllowAndKeep && canKeep)
            return await folders.AddAsync(chat.Owner, chat.ProjectId ?? userId!, folder, ct).ConfigureAwait(false);
        return userId is null || sessionId is null
            ? "A folder can only be allowed in a conversation."
            : await folders.AddForChatAsync(userId, sessionId, folder, ct).ConfigureAwait(false);
    }

    private static bool IsNewFile(string toolName, string path) =>
        string.Equals(toolName, "Write", StringComparison.OrdinalIgnoreCase) && !File.Exists(path) && Path.GetFileName(path).Length > 0;

    private static string Fix(ChatFolders chat) => chat.Owner == FolderOwner.Project
        ? "Folders can be added in the project's Settings, under Folders on disk."
        : "Folders can be added in Settings, under Folders Sovrant may use.";

    private static FolderGateResult Refuse(JsonElement input, string why) => new(input) { Refusal = why };

    /// <summary>The folder to allow for a path: where it really is, or the folder itself when it is one.</summary>
    private static string? FolderOf(string path)
    {
        if (FolderPath.Normalize(path) is not { } text || FolderPath.FollowLinks(text) is not { } target)
            return null;
        var full = target.Length == 0 ? "/" : target;
        var folder = Directory.Exists(full) ? full : full[..Math.Max(full.LastIndexOf('/', StringComparison.Ordinal), 0)];
        return folder.Length == 0 ? "/" : FolderPath.HasDrive(folder) ? folder.Replace('/', '\\') : folder;
    }
}
