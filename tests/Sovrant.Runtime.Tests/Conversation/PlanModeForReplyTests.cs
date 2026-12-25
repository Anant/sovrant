using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Runtime.Tests.Conversation;

public sealed class PlanModeForReplyTests
{
    [Theory]
    [InlineData(true, PermissionMode.Plan)]
    [InlineData(false, PermissionMode.Default)]
    public void ThePersonsOwnPlanMode_ComesBackAfterTheReply(bool leftForReply, PermissionMode after)
    {
        var session = new SessionConfig { PermissionMode = PermissionMode.Plan };

        using (PlanModeForReply.Begin(session))
        {
            session.PermissionMode = PermissionMode.Default;
            session.LeftPlanModeForReply = leftForReply;
        }

        Assert.Equal(after, session.PermissionMode);
        Assert.False(session.LeftPlanModeForReply);
    }
}
