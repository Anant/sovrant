using System.Net;
using Sovrant.Commands;
using Sovrant.Commands.Commands;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Cli;

/// <summary>What the command line does differently when it is connected to a server.</summary>
internal static class ConnectedMode
{
    /// <summary>A conversation the server runs.</summary>
    /// <param name="pool">The connected session pool.</param>
    /// <param name="sessionId">The conversation to continue, or null for a new one.</param>
    /// <param name="permissionMode">The value of <c>--permission-mode</c>, or null to leave the server's.</param>
    /// <param name="ct">Cancels the request.</param>
    public static async Task<IConversationRuntime> OpenAsync(
        IRuntimeSessionPool pool, string? sessionId, string? permissionMode, CancellationToken ct)
    {
        var pooled = await pool.GetOrCreateAsync(sessionId ?? Guid.NewGuid().ToString("N"), ct: ct).ConfigureAwait(false);
        if (Enum.TryParse<PermissionMode>(permissionMode, ignoreCase: true, out var mode))
            pooled.Config.PermissionMode = mode;
        return pooled.Runtime;
    }

    /// <summary>The slash commands that work while connected. The others act on this computer's runtime.</summary>
    public static SlashCommandDispatcher Commands() => new([new Help(), new Clear(), new ExitCommand(), new ServerChooses("model"), new ServerChooses("provider")]);

    /// <summary>Why a command can't run while connected.</summary>
    public static string LocalOnly(string what) =>
        $"{what} isn't available while connected to a server. Run 'sovrant disconnect' to use it on this computer.";

    /// <summary>A plain explanation of a failed connection, or null when <paramref name="ex"/> is something else.</summary>
    public static string? Explain(Exception ex, string url) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
            $"The server at {url} didn't accept your sign-in. Run 'sovrant login', or set SOVRANT_API_TOKEN if you use SOVRANT_SERVER_URL.",
        HttpRequestException or System.Net.WebSockets.WebSocketException or UriFormatException =>
            $"Couldn't reach the server at {url}: {ex.Message}",
        _ => null,
    };

    private sealed class ServerChooses(string name) : ISlashCommand
    {
        public string Name => name;
        public IReadOnlyList<string> Aliases => [];
        public string Description => $"The server chooses the {name}.";

        public Task<SlashCommandResult> ExecuteAsync(string args, CancellationToken ct = default) =>
            Task.FromResult(new SlashCommandResult(
                $"The server chooses the {name} while you're connected.\nRun 'sovrant disconnect' to use this computer's providers."));
    }

    private sealed class Help : ISlashCommand
    {
        public string Name => "help";
        public IReadOnlyList<string> Aliases => [];
        public string Description => "Show this help message.";

        public Task<SlashCommandResult> ExecuteAsync(string args, CancellationToken ct = default) =>
            Task.FromResult(new SlashCommandResult(
                "While connected to a server: /help, /clear (start a new chat), /exit, and this folder's .sovrant/commands.\n"
                + "Other commands work after 'sovrant disconnect'."));
    }

    private sealed class Clear : ISlashCommand
    {
        public string Name => "clear";
        public IReadOnlyList<string> Aliases => [];
        public string Description => "Start a new chat.";

        public Task<SlashCommandResult> ExecuteAsync(string args, CancellationToken ct = default) =>
            Task.FromResult(new SlashCommandResult("Started a new chat.", ShouldClearHistory: true));
    }
}
