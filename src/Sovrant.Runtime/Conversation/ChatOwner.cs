using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Session;

namespace Sovrant.Runtime.Conversation;

/// <summary>Whose chat a tool is running in, so what it makes belongs to that person whatever the model passed.</summary>
public static class ChatOwner
{
    /// <summary>
    /// The owner named on the current work, or null. Unlike <see cref="GetAsync"/> it reads nothing from storage.
    /// </summary>
    public static string? Named =>
        SessionContext.Current?.OwnerUserId ?? TurnContext.Current?.OwnerUserId ?? AmbientPrincipal.Current?.UserId;

    /// <summary>
    /// The person's user id, or null outside a chat (a tool server, a schedule). Desktop and the command line don't name
    /// the owner with each message, so it is then read from the saved conversation.
    /// </summary>
    public static async Task<string?> GetAsync(ISessionStore? sessions, CancellationToken ct = default)
    {
        var named = Named;
        if (!string.IsNullOrEmpty(named))
            return named;
        return sessions is not null && (SessionContext.Current?.SessionId ?? TurnContext.Current?.SessionId) is { Length: > 0 } session
            ? await sessions.GetOwnerAsync(session, ct).ConfigureAwait(false)
            : null;
    }
}
