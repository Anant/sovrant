using Sovrant.Runtime.Conversation;
using Sovrant.Tools.Mcp;

namespace Sovrant.Tools.Tests;

public sealed class McpChatSelectionTests
{
    [Fact]
    public void With_Nothing_Ticked_No_Server_Can_Be_Reached()
    {
        using var _ = SessionContext.Push(new SessionConfig { AllowedMcpServers = [] });

        Assert.False(McpChatSelection.Allows("github"));
    }

    [Fact]
    public void Only_Ticked_Servers_Can_Be_Reached()
    {
        using var _ = SessionContext.Push(new SessionConfig { AllowedMcpServers = ["github"] });

        Assert.True(McpChatSelection.Allows("GitHub"));
        Assert.False(McpChatSelection.Allows("pixellab"));
    }

    [Fact]
    public void Without_A_Selection_Every_Server_Can_Be_Reached()
    {
        using var _ = SessionContext.Push(new SessionConfig());

        Assert.True(McpChatSelection.Allows("github"));
    }
}
