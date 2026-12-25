using Sovrant.Runtime.Conversation;

namespace Sovrant.Runtime.Session;

/// <summary>Phase 152 — what Web and Desktop do with message versions, in one place.</summary>
public static class VersionActions
{
    /// <summary>
    /// Starts a new version of a message: the conversation now ends just before it, also for the model, and the next message
    /// sent is the new version. False when the message is not in the caller's conversation.
    /// </summary>
    public static async Task<bool> StartAsync(ISessionStore store, IRuntimeSessionPool pool, string sessionId, string entryId,
        string? ownerUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(pool);
        if (!await store.StartVersionAsync(sessionId, entryId, ownerUserId, ct).ConfigureAwait(false)) return false;
        await pool.ReloadAsync(sessionId, ownerUserId, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Puts another version on screen, and in front of the model.</summary>
    public static async Task<bool> ShowAsync(ISessionStore store, IRuntimeSessionPool pool, string sessionId, string entryId,
        string? ownerUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(pool);
        if (!await store.ShowVersionAsync(sessionId, entryId, ownerUserId, ct).ConfigureAwait(false)) return false;
        await pool.ReloadAsync(sessionId, ownerUserId, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The saved entry of each message the person sent, as they are on screen. Matched from the newest back, by text:
    /// the screen can also hold messages that were never saved (a command answered by the app). Null where none matches.
    /// </summary>
    public static IReadOnlyList<string?> Match(IReadOnlyList<string> onScreen, IReadOnlyList<SessionEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(onScreen);
        ArgumentNullException.ThrowIfNull(entries);
        var saved = entries.Where(e => e.Role == "user").ToList();
        var ids = new string?[onScreen.Count];
        var next = saved.Count - 1;
        for (var i = onScreen.Count - 1; i >= 0; i--)
        {
            for (var j = next; j >= 0; j--)
            {
                if (!string.Equals(saved[j].Content, onScreen[i], StringComparison.Ordinal)) continue;
                ids[i] = saved[j].Id;
                next = j - 1;
                break;
            }
        }

        return ids;
    }
}
