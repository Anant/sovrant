using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Web.Services;

/// <summary>
/// Connected to a server, everything that talks to it belongs to one signed-in person, so whatever
/// may be built on those services has to as well. This app's own runtime is mostly registered once
/// for the process; connected, each of its services gets one instance per browser tab or request
/// instead, apart from the few below that hold this app's own store and sign-ins.
/// </summary>
internal static class PerPersonServices
{
    // Shared by everyone: the local database, what Web keeps in it for sign-in, and the app's own plumbing.
    private static readonly HashSet<Type> s_shared =
    [
        typeof(IStorageProvider),
        typeof(SqliteStorageProvider),
        typeof(ICredentialStore),
        typeof(IWebSignInService),
        typeof(IWorkspaceSettingsStore),
        typeof(WebSignInPolicySource),
        typeof(IToolConfirmationHandler), // questions are routed to their owner
    ];

    /// <summary>
    /// Makes the runtime's singletons scoped. Its background services are removed: that work is the
    /// server's. This app's own singletons (in this assembly) stay as they are.
    /// </summary>
    internal static void ScopeRuntime(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var d = services[i];
            if (d.Lifetime != ServiceLifetime.Singleton || d.IsKeyedService || d.ServiceType.IsGenericTypeDefinition)
                continue;

            if (d.ServiceType == typeof(IHostedService))
            {
                if (IsRuntime(d.ImplementationType ?? d.ImplementationFactory?.Method.DeclaringType))
                    services.RemoveAt(i);
            }
            else if (IsRuntime(d.ServiceType) && !s_shared.Contains(d.ServiceType) && d.ServiceType.Name != "ISqliteConnectionFactory" // internal to the runtime
                && d.ImplementationInstance is null)
            {
                services[i] = d.ImplementationFactory is { } factory
                    ? ServiceDescriptor.Describe(d.ServiceType, factory, ServiceLifetime.Scoped)
                    : ServiceDescriptor.Describe(d.ServiceType, d.ImplementationType!, ServiceLifetime.Scoped);
            }
        }
    }

    private static bool IsRuntime(Type? type) =>
        type is not null
        && type.Assembly != typeof(PerPersonServices).Assembly
        && type.Assembly.GetName().Name?.StartsWith("Sovrant.", StringComparison.Ordinal) == true;
}
