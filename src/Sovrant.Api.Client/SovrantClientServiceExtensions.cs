using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;
using Sovrant.Tools.Extended;

namespace Sovrant.Client.Remote;

/// <summary>
/// Registers all services needed for remote Sovrant server mode.
/// Call <see cref="AddSovrantClient"/> instead of <c>AddSovrantRuntime()</c> when connecting
/// to a shared <c>Sovrant.Server</c> instance.
/// </summary>
public static class SovrantClientServiceExtensions
{
    /// <summary>
    /// Registers remote-mode service implementations that proxy to a Sovrant server, for an app one
    /// person uses (Desktop, CLI).
    /// </summary>
    public static IServiceCollection AddSovrantClient(
        this IServiceCollection services,
        SovrantRemoteOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        RequireUrl(options.Url);
        services.AddSingleton(options);
        return Register(services, ServiceLifetime.Singleton);
    }

    /// <summary>
    /// The same services for an app many people use at once (Web): each scope (a browser tab or a
    /// request) gets its own client, connection and token from <paramref name="optionsForScope"/>.
    /// </summary>
    public static IServiceCollection AddSovrantClientPerUser(
        this IServiceCollection services,
        Func<IServiceProvider, SovrantRemoteOptions> optionsForScope)
    {
        ArgumentNullException.ThrowIfNull(optionsForScope);
        services.AddScoped(optionsForScope);
        return Register(services, ServiceLifetime.Scoped);
    }

    private static void RequireUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException(
                "Server URL must be set when RuntimeMode is 'remote'.");
    }

    private const string HandlerName = "SovrantApi";

    private static IServiceCollection Register(IServiceCollection services, ServiceLifetime lifetime)
    {
        void Add<TService, TImplementation>() where TImplementation : class =>
            services.Add(new ServiceDescriptor(typeof(TService), sp => Create<TImplementation>(sp), lifetime));
        void AddSelf<T>() where T : class => Add<T, T>();

        Add<RemoteConnectionState, RemoteConnectionState>();

        // Connections to the server are pooled and shared; who is asking is added per client below.
        services.AddHttpClient(HandlerName);
        services.Add(new ServiceDescriptor(typeof(ServerHttp), sp => new ServerHttp(
            sp.GetRequiredService<IHttpMessageHandlerFactory>(),
            sp.GetRequiredService<SovrantRemoteOptions>(),
            sp.GetRequiredService<RemoteConnectionState>()), lifetime));

        // SignalR streaming client.
        AddSelf<SignalRStreamingClient>();

        // Remote service implementations.
        Add<IRuntimeSessionPool, RemoteRuntimeSessionPool>();
        Add<ISessionStore, RemoteSessionStore>();
        Add<ISessionFolderStore, RemoteSessionFolderStore>();
        Add<IProjectConversationMover, RemoteProjectConversationMover>();
        Add<ISessionLinkResolver, RemoteSessionLinkResolver>();
        AddSelf<RemoteToolRegistry>();
        services.Add(new ServiceDescriptor(typeof(IToolRegistry), sp => sp.GetRequiredService<RemoteToolRegistry>(), lifetime));
        Add<IArtifactStore, RemoteArtifactStore>();
        services.RemoveAll<Sovrant.Runtime.Memory.IMemoryStore>();
        Add<Sovrant.Runtime.Memory.IMemoryStore, RemoteMemoryStore>();
        services.RemoveAll<Sovrant.Runtime.Library.ILibraryService>();
        Add<Sovrant.Runtime.Library.ILibraryService, RemoteLibraryService>();
        services.RemoveAll<Sovrant.Runtime.Skills.ISkillService>();
        Add<Sovrant.Runtime.Skills.ISkillService, RemoteSkillService>();
        Add<Sovrant.Agents.Teams.ITeamWorkbench, RemoteTeamWorkbench>();
        Add<Sovrant.Runtime.Workflows.IWorkflowWorkbench, RemoteWorkflowWorkbench>();
        Add<Sovrant.Agents.Shared.IAgentWorkbench, RemoteAgentWorkbench>();
        Add<Sovrant.Runtime.ChatFiles.IChatFiles, RemoteChatFiles>();
        Add<IProjectFiles, RemoteProjectFiles>();
        Add<ICodeFolderAdmin, RemoteCodeFolderAdmin>();
        services.RemoveAll<Sovrant.Runtime.Governance.IGovernanceAdmin>();
        Add<Sovrant.Runtime.Governance.IGovernanceAdmin, RemoteGovernanceAdmin>();
        Add<Sovrant.Runtime.Providers.IProviderAdmin, RemoteProviderAdmin>();
        // Replaced, not added to: the local one would otherwise be left needing the services replaced here.
        services.RemoveAll<Sovrant.Runtime.Providers.IPersonModels>();
        Add<Sovrant.Runtime.Providers.IPersonModels, RemotePersonModels>();
        Add<Sovrant.Runtime.Preferences.IServerPreferences, RemoteServerPreferences>();

        // Projects, workspaces and people, as the server knows them.
        AddSelf<ServerApi>();
        Add<IProjectService, RemoteProjectService>();
        Add<IWorkspaceService, RemoteWorkspaceService>();
        Add<IUserService, RemoteUserService>();

        // Folders on disk and remembered approvals, kept by the server (Phase 161).
        AddSelf<RemoteFolderService>();
        services.Add(new ServiceDescriptor(typeof(IFolderService), sp => sp.GetRequiredService<RemoteFolderService>(), lifetime));
        Add<IRememberedApprovalService, RemoteRememberedApprovalService>();

        // The app shows the server's questions with its own handler. Without one, everything is refused.
        services.TryAddSingleton<IToolConfirmationHandler, DenyAllConfirmationHandler>();

        // User input — not available in remote mode (server handles it).
        services.AddSingleton<IUserInputProvider, RemoteUserInputProvider>();

        // Identity adapter — lets existing login/register UI work against the server.
        Add<IIdentityService, RemoteIdentityService>();

        return services;
    }

    // The remote services ask for an IHttpClientFactory; they get this scope's own, so that each
    // request carries the right person's token.
    private static T Create<T>(IServiceProvider services) where T : class =>
        typeof(T).GetConstructors().SelectMany(c => c.GetParameters()).Any(p => p.ParameterType == typeof(IHttpClientFactory))
            ? ActivatorUtilities.CreateInstance<T>(services, services.GetRequiredService<ServerHttp>())
            : ActivatorUtilities.CreateInstance<T>(services);
}

/// <summary>Clients for the server that send this scope's token.</summary>
internal sealed class ServerHttp(IHttpMessageHandlerFactory handlers, SovrantRemoteOptions options, RemoteConnectionState state) : IHttpClientFactory
{
    public HttpClient CreateClient(string name)
    {
#pragma warning disable CA2000 // the returned client owns the handler and disposes it
        var handler = new SovrantApiDelegatingHandler(options, state) { InnerHandler = handlers.CreateHandler("SovrantApi") };
#pragma warning restore CA2000
        // The pooled handler underneath ignores disposal; the factory retires it itself.
        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri(options.Url!.TrimEnd('/')),
            Timeout = TimeSpan.FromSeconds(120),
        };
    }
}

/// <summary>
/// Returns a fixed message when the engine asks for user input in remote mode.
/// </summary>
public sealed class RemoteUserInputProvider : IUserInputProvider
{
    public Task<string> AskAsync(string question, CancellationToken ct = default) =>
        Task.FromResult("[User input is not available in remote mode. Please proceed without it.]");
}
