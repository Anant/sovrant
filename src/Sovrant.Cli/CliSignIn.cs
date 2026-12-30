using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Users;

namespace Sovrant.Cli;

/// <summary>Signing in by asking at the terminal, for setup and for the chat.</summary>
internal static class CliSignIn
{
    /// <summary>Asks until sign-in works. Null when the person leaves the email empty.</summary>
    internal static async Task<string?> AskAsync(IServiceProvider services, ISetupPrompts ask, string signInKey, CancellationToken ct)
    {
        var identity = services.GetRequiredService<IIdentityService>();
        while (true)
        {
            var email = await ask.AskAsync("Email", secret: false, ct).ConfigureAwait(false);
            if (email.Length == 0)
                return null;
            var password = await ask.AskAsync("Password", secret: true, ct).ConfigureAwait(false);
            var result = await identity.LoginAsync(email, password, ct: ct).ConfigureAwait(false);
            if (result is { Success: true, Token: { } issued, UserId: { } id })
            {
                await services.GetRequiredService<ICredentialStore>().StoreAsync(signInKey, issued, ct).ConfigureAwait(false);
                return id;
            }
            ask.Say($"✗ {result.Error ?? "Sign-in failed."} Leave the email empty to stop.");
        }
    }

    /// <summary>
    /// When the chat can't tell whose provider to use, asks the person to sign in and switches to theirs.
    /// Null when there was nothing to ask or they didn't sign in.
    /// </summary>
    internal static async Task<string?> ForChatAsync(IServiceProvider services, ISetupPrompts ask, string signInKey, CancellationToken ct)
    {
        var config = services.GetRequiredService<SovrantConfig>();
        if (config.InactiveProviderReason != CliProviderSettings.SignInMessage)
            return null;

        ask.Say("More than one account on this computer has a provider.");
        ask.Say("Sign in to use yours, or leave the email empty to skip:");
        var id = await AskAsync(services, ask, signInKey, ct).ConfigureAwait(false);
        if (id is null)
            return null;

        var permissionMode = config.PermissionMode;
        await services.ApplyUserPreferencesForUserAsync(id, ct).ConfigureAwait(false);
        config.PermissionMode = permissionMode;
        await CliProviderSettings.KeepKeyFromLocalProviderAsync(services, id, ct).ConfigureAwait(false);
        // Still switched off when the account has no provider chosen: the saved key stays where it is.
        if (IsOff(config))
            config.DeactivateProvider(CliProviderSettings.NoneChosenMessage);

        var user = await services.GetRequiredService<IUserService>().GetAsync(id, ct).ConfigureAwait(false);
        ask.Say($"✓ Signed in as {user?.Email ?? id}.");
        return id;
    }

    private static bool IsOff(SovrantConfig config) => config.InactiveProviderReason is not null;

    /// <summary>"email · provider · model", for what the chat is about to use; null with no account or provider.</summary>
    internal static async Task<string?> UsingAsync(IServiceProvider services, string userId, CancellationToken ct)
    {
        var config = services.GetRequiredService<SovrantConfig>();
        var user = await services.GetRequiredService<IUserService>().GetAsync(userId, ct).ConfigureAwait(false);
        var profile = await CliProviderSettings.ActiveProfileAsync(services, userId, ct).ConfigureAwait(false);
        return user is null || profile is null || config.InactiveProviderReason is not null
            ? null
            : $"{user.Email} · {profile.Name} · {(string.IsNullOrEmpty(config.Model) ? "no model chosen (use /model)" : config.Model)}";
    }
}
