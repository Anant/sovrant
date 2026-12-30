using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Cli;

/// <summary>
/// Picks whose saved provider and model the command line uses. Web and Desktop save them under the
/// signed-in account, not under the computer user name.
/// </summary>
internal static class CliProviderSettings
{
    internal const string SignInMessage =
        "A provider is set up on this computer, but the command line can't tell which account's to use, " +
        "so the saved key was not sent. Run 'sovrant login', or set LLM_BASE_URL to the address the key is for.";

    /// <summary>Initialises the runtime with the right account's provider.</summary>
    internal static async Task InitializeAsync(
        IServiceProvider services, string signInKey, CancellationToken ct, Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        await services.GetRequiredService<IStorageProvider>().InitializeAsync(ct).ConfigureAwait(false);

        var computerUser = env("SOVRANT_USER_ID") ?? Environment.UserName;
        var account = env("SOVRANT_USER_ID")
            ?? await SignedInUserAsync(services, signInKey, ct).ConfigureAwait(false)
            ?? await AccountWithProviderAsync(services, computerUser, ct).ConfigureAwait(false);

        var config = services.GetRequiredService<SovrantConfig>();
        var permissionMode = config.PermissionMode;
        await services.InitializeRuntimeAsync(account, ct).ConfigureAwait(false);

        // How much to ask before acting comes from --permission-mode and the config, which the permission
        // policy was built with. A mode saved in the apps would only change what is reported.
        config.PermissionMode = permissionMode;

        // With no address chosen, a request goes to OpenAI. A key saved for another provider must not.
        if (config.BaseUrl is null
            && !await HasProviderAsync(services, account, ct).ConfigureAwait(false)
            && await AnotherAddressIsSavedAsync(services, ct).ConfigureAwait(false))
        {
            config.DeactivateProvider(SignInMessage);
        }
    }

    /// <summary>True when any account on this computer has saved a provider.</summary>
    internal static async Task<bool> HasSavedProviderAsync(IServiceProvider services, CancellationToken ct, Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var profiles = services.GetRequiredService<IProviderProfileStore>();
        var owners = (await services.GetRequiredService<IUserService>().ListAsync(ct: ct).ConfigureAwait(false))
            .Select(u => u.UserId)
            .Append(env("SOVRANT_USER_ID") ?? Environment.UserName);
        foreach (var owner in owners)
        {
            if ((await profiles.ListAsync(owner, ct).ConfigureAwait(false)).Count > 0)
                return true;
        }
        return false;
    }

    /// <summary>The account signed in with <c>sovrant login</c> on this computer, if any.</summary>
    private static async Task<string?> SignedInUserAsync(IServiceProvider services, string signInKey, CancellationToken ct)
    {
        var token = await services.GetRequiredService<ICredentialStore>().RetrieveAsync(signInKey, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(token))
            return null;
        var resolved = await services.GetRequiredService<ITokenService>().ResolveAsync(token, ct).ConfigureAwait(false);
        return resolved?.Token.UserId;
    }

    /// <summary>
    /// Without a sign-in: the computer user if they have a provider, otherwise the only account that does.
    /// With several, none of them is picked for the person.
    /// </summary>
    private static async Task<string> AccountWithProviderAsync(IServiceProvider services, string computerUser, CancellationToken ct)
    {
        if (await HasProviderAsync(services, computerUser, ct).ConfigureAwait(false))
            return computerUser;

        var found = new List<string>();
        foreach (var user in await services.GetRequiredService<IUserService>().ListAsync(ct: ct).ConfigureAwait(false))
        {
            if (await HasProviderAsync(services, user.UserId, ct).ConfigureAwait(false))
                found.Add(user.UserId);
        }
        return found.Count == 1 ? found[0] : computerUser;
    }

    /// <summary>True when the account, or the workspace for everyone, has a provider picked.</summary>
    private static async Task<bool> HasProviderAsync(IServiceProvider services, string userId, CancellationToken ct)
    {
        var id = await services.GetRequiredService<IWorkspaceSettingsStore>()
                .GetGlobalAsync(WorkspaceSettingsKeys.ActiveProviderProfileId, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(id))
            id = await services.GetRequiredService<IUserPreferenceStore>()
                .GetAsync(userId, UserPreferenceKeys.ActiveProviderProfileId, ct).ConfigureAwait(false);
        return !string.IsNullOrEmpty(id)
            && await services.GetRequiredService<IProviderProfileStore>().GetAsync(id, ct).ConfigureAwait(false) is not null;
    }

    private static async Task<bool> AnotherAddressIsSavedAsync(IServiceProvider services, CancellationToken ct)
    {
        var profiles = services.GetRequiredService<IProviderProfileStore>();
        foreach (var user in await services.GetRequiredService<IUserService>().ListAsync(ct: ct).ConfigureAwait(false))
        {
            foreach (var profile in await profiles.ListAsync(user.UserId, ct).ConfigureAwait(false))
            {
                if (Uri.TryCreate(profile.BaseUrl, UriKind.Absolute, out var address)
                    && !string.Equals(address.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }
}
