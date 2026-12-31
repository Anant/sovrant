using Sovrant.Runtime.Library;
using Sovrant.Runtime.Skills;

namespace Sovrant.Runtime.Conversation;

// Phase 169: the team's skills this message carries.
public sealed partial class ConversationRuntime
{
    private readonly ISkillService? _skills;

    private async Task<string> SkillNoteAsync(LibraryChat? chat, string message, CancellationToken ct)
    {
        if (chat is null || _skills is null)
            return string.Empty;
        try
        {
            var note = await _skills.NoteAsync(chat, SessionContext.Current?.SessionId ?? _sessionId, message, ct).ConfigureAwait(false);
            return _sanitizer?.SanitizeRawText(note) ?? note;
        }
#pragma warning disable CA1031 // a skill that can't be read never stops a reply
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogSkillsUnavailable(_logger, ex);
            return string.Empty;
        }
    }

    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "The skills couldn't be read for this reply")]
    private static partial void LogSkillsUnavailable(Microsoft.Extensions.Logging.ILogger logger, Exception ex);
}
