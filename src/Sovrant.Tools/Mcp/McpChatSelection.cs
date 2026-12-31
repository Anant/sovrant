using Sovrant.Runtime.Conversation;

namespace Sovrant.Tools.Mcp;

/// <summary>
/// The integrations switched on for the running conversation. The tools that reach a server by name check this, so that
/// an unticked server is not reachable through them either.
/// </summary>
internal static class McpChatSelection
{
    /// <summary>True when the conversation has no selection at all (command line, API) or the server is in it.</summary>
    public static bool Allows(string server) =>
        SessionContext.Current?.AllowedMcpServers is not { } allowed
        || allowed.Contains(server, StringComparer.OrdinalIgnoreCase);

    public static string Refusal(string server) => $"The integration '{server}' is not switched on for this chat.";
}
