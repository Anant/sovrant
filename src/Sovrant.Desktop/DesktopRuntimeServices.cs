using Microsoft.Extensions.DependencyInjection;
using Sovrant.Engine.Microsoft;
using Sovrant.Agents;
using Sovrant.Client.Remote;
using Sovrant.Commands;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Permissions;
using Sovrant.Tools;
using Sovrant.Tools.Extended;

namespace Sovrant.Desktop;

/// <summary>Registers the runtime that runs inside the Desktop app.</summary>
public static class DesktopRuntimeServices
{
    /// <summary>
    /// Adds the runtime, then puts Desktop's own prompts back in front of it. The order matters: the
    /// last registration wins, and the runtime's defaults refuse every approval and answer no question.
    /// </summary>
    public static IServiceCollection AddEmbeddedRuntime(
        this IServiceCollection services, SovrantConfig config, BootstrapConfig bootstrap, DesktopConfirmationHandler confirmationHandler)
    {
        services.AddSovrantRuntime(config, bootstrap);
        services.AddSovrantTools();
        services.AddMicrosoftAgentEngine();
        services.AddOrchestrationSystem();
        services.AddSovrantCommands();

        services.AddSingleton<IToolConfirmationHandler>(confirmationHandler);
        services.AddSingleton<IUserInputProvider, DesktopUserInputProvider>();
        return services;
    }

    /// <summary>
    /// Makes the app use a server. The pages also need this app's own services (preferences, commands, onboarding), so
    /// this comes after <see cref="AddEmbeddedRuntime"/> and replaces everything the server knows better. Pages that
    /// would still read this app's data are not shown (<see cref="ViewModels.MainViewModel.WorksWhileConnected"/>).
    /// </summary>
    public static IServiceCollection ConnectToServer(this IServiceCollection services, SovrantRemoteOptions options)
    {
        services.AddSovrantClient(options);
        services.AddSingleton<ISlashCommandPolicy, ConnectedAppCommandPolicy>();
        return services;
    }
}
