using System.Runtime.CompilerServices;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Tools.PlanMode;

/// <summary>Remembers the mode to go back to: per conversation, or per process when there is none.</summary>
internal static class PlanModeMemory
{
    private static readonly ConditionalWeakTable<IPermissionModeAccessor, StrongBox<PermissionMode?>> s_outsideSessions = new();

    public static void Remember(IPermissionModeAccessor accessor, PermissionMode mode)
    {
        if (SessionContext.Current is { } session)
            session.ModeBeforePlan = mode;
        else
            s_outsideSessions.GetOrCreateValue(accessor).Value = mode;
    }

    public static PermissionMode? Recall(IPermissionModeAccessor accessor) =>
        SessionContext.Current is { } session
            ? session.ModeBeforePlan
            : s_outsideSessions.TryGetValue(accessor, out var box) ? box.Value : null;

    public static void Forget(IPermissionModeAccessor accessor)
    {
        if (SessionContext.Current is { } session)
            session.ModeBeforePlan = null;
        else
            s_outsideSessions.Remove(accessor);
    }
}
