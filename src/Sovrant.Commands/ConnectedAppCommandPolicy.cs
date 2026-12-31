namespace Sovrant.Commands;

/// <summary>
/// In an app that is connected to a server, commands run in the app and not on the server. Only those that
/// touch nothing but the chat on screen are allowed, so none of them shows or changes the wrong data.
/// </summary>
public sealed class ConnectedAppCommandPolicy : ISlashCommandPolicy
{
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "clear", "help" };

    public string? GetBlockReason(string commandName) =>
        Allowed.Contains(commandName) ? null : $"/{commandName} isn't available while Sovrant is connected to a server.";
}
