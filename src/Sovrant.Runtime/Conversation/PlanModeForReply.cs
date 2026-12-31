using Sovrant.Runtime.Permissions;

namespace Sovrant.Runtime.Conversation;

/// <summary>Puts a conversation back in the person's own Plan mode once the reply they approved a plan for has ended.</summary>
internal sealed class PlanModeForReply : IDisposable
{
    private readonly SessionConfig _session;
    private readonly PermissionMode? _before;

    private PlanModeForReply(SessionConfig session)
    {
        _session = session;
        _before = session.PermissionMode;
        session.LeftPlanModeForReply = false;
    }

    public static PlanModeForReply? Begin(SessionConfig? session) => session is null ? null : new(session);

    public void Dispose()
    {
        if (!_session.LeftPlanModeForReply) return;
        _session.LeftPlanModeForReply = false;
        _session.PermissionMode = _before;
    }
}
