using Sovrant.Runtime.Library;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Conversation;

// Phase 169: the Library as this conversation may read it.
public sealed partial class ConversationRuntime
{
    private readonly ILibraryService? _library;
    private LibraryChat? _replyLibraryChat;

    private async Task<LibraryChat?> LibraryChatAsync(CancellationToken ct)
    {
        if (_library is null)
            return null;
        try
        {
            var userId = SessionContext.Current?.OwnerUserId ?? _ownerUserId ?? Auth.AmbientPrincipal.Current?.UserId;
            var sessionId = SessionContext.Current?.SessionId ?? _sessionId;
            if (string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(sessionId))
                userId = await _sessionStore.GetOwnerAsync(sessionId, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(userId))
                userId = WorkspaceIdentity.CurrentUserId;
            var workspaceId = SessionContext.Current?.WorkspaceId
                ?? Environment.GetEnvironmentVariable("SOVRANT_WORKSPACE_ID")
                ?? Auth.AmbientPrincipal.Current?.WorkspaceId;
            return await _library.ChatAsync(userId, sessionId, workspaceId, ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // the Library never stops a reply
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogLibraryUnavailable(_logger, ex);
            return null;
        }
    }

    private async Task<string> LibraryNoteAsync(LibraryChat? chat, CancellationToken ct)
    {
        if (chat is null || _library is null)
            return string.Empty;
        try
        {
            var note = await _library.NoteAsync(chat, ct).ConfigureAwait(false);
            return _sanitizer?.SanitizeRawText(note) ?? note;
        }
#pragma warning disable CA1031
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogLibraryUnavailable(_logger, ex);
            return string.Empty;
        }
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "The Library couldn't be read for this reply")]
    private static partial void LogLibraryUnavailable(Microsoft.Extensions.Logging.ILogger logger, Exception ex);
}
