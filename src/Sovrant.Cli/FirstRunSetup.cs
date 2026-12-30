using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Api.Auth;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Cli;

/// <summary>
/// <c>sovrant init</c>: account, provider, key and model, saved where Desktop and Web keep them.
/// The provider and model are saved only once all of them are known.
/// </summary>
internal sealed class FirstRunSetup(
    IServiceProvider services, ISetupPrompts ask, HttpClient http, string signInKey, Func<string, string?> env,
    bool initial = true)
{
    private const int MaxTokens = 32000;
    private const string Retry = "Try again";
    private const string EnterKeyAgain = "Enter it again";
    private const string OtherProvider = "Pick another provider";
    private const string TypeModel = "Type the model name myself";
    private const string Stop = "Stop";

    /// <summary>True when there is no account and no provider, so a bare <c>sovrant</c> starts setup.</summary>
    internal static async Task<bool> IsNeededAsync(IServiceProvider services, CancellationToken ct)
        => await services.GetRequiredService<IIdentityService>().IsFirstRunAsync(ct).ConfigureAwait(false);

    /// <summary>Runs setup. False when it stopped before a provider and model were saved.</summary>
    internal async Task<bool> RunAsync(CancellationToken ct)
    {
        ask.Say("Welcome to Sovrant. Let's connect a model. Press Esc in a list, or Ctrl+C, to stop.");
        ask.Say("");

        var user = await AccountAsync(ct).ConfigureAwait(false);
        if (user is null)
            return Stopped();

        var admin = string.Equals(user.Role, "admin", StringComparison.OrdinalIgnoreCase);
        return admin
            ? await AddProviderAsync(user.UserId, ct).ConfigureAwait(false)
            : await PickAllowedAsync(user.UserId, ct).ConfigureAwait(false);
    }

    private bool Stopped()
    {
        ask.Say(initial ? "Setup stopped. No provider was saved. Run 'sovrant init' to start again." : "Nothing was added.");
        return false;
    }

    // ── Account ──────────────────────────────────────────────────────────────

    private async Task<User?> AccountAsync(CancellationToken ct)
    {
        var identity = services.GetRequiredService<IIdentityService>();
        var users = services.GetRequiredService<IUserService>();
        ask.Say("Step 1 of 4 · Your account");

        if (await identity.IsFirstRunAsync(ct).ConfigureAwait(false))
            return await CreateAccountAsync(identity, users, ct).ConfigureAwait(false);

        var store = services.GetRequiredService<ICredentialStore>();
        var token = await store.RetrieveAsync(signInKey, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(token)
            && await services.GetRequiredService<ITokenService>().ResolveAsync(token, ct).ConfigureAwait(false) is { } resolved
            && await users.GetAsync(resolved.Token.UserId, ct).ConfigureAwait(false) is { } signedIn)
        {
            ask.Say($"✓ Signed in as {signedIn.Email}.");
            return signedIn;
        }

        ask.Say("Sign in with your Sovrant Desktop or Web account.");
        while (true)
        {
            var email = await ask.AskAsync("Email", secret: false, ct).ConfigureAwait(false);
            if (email.Length == 0)
                return null;
            var password = await ask.AskAsync("Password", secret: true, ct).ConfigureAwait(false);
            var result = await identity.LoginAsync(email, password, ct: ct).ConfigureAwait(false);
            if (result is { Success: true, Token: { } issued, UserId: { } id })
            {
                await store.StoreAsync(signInKey, issued, ct).ConfigureAwait(false);
                ask.Say("✓ Signed in.");
                return await users.GetAsync(id, ct).ConfigureAwait(false);
            }
            ask.Say($"✗ {result.Error ?? "Sign-in failed."} Leave the email empty to stop.");
        }
    }

    private async Task<User?> CreateAccountAsync(IIdentityService identity, IUserService users, CancellationToken ct)
    {
        ask.Say("The same account signs you in to Sovrant Desktop and Web on this computer.");
        while (true)
        {
            var email = await ask.AskAsync("Email", secret: false, ct).ConfigureAwait(false);
            if (email.Length == 0)
                return null;
            var password = await ask.AskAsync("Password", secret: true, ct).ConfigureAwait(false);
            if (password != await ask.AskAsync("Again", secret: true, ct).ConfigureAwait(false))
            {
                ask.Say("✗ The passwords don't match.");
                continue;
            }

            var result = await identity.RegisterAsync(email, password, ct: ct).ConfigureAwait(false);
            if (result is { Success: true, UserId: { } id })
            {
                if (result.Token is { } token)
                    await services.GetRequiredService<ICredentialStore>().StoreAsync(signInKey, token, ct).ConfigureAwait(false);
                ask.Say("✓ Account created. You are the admin.");
                return await users.GetAsync(id, ct).ConfigureAwait(false);
            }
            ask.Say($"✗ {result.Error} Leave the email empty to stop.");
        }
    }

    // ── An admin adds a provider ─────────────────────────────────────────────

    /// <summary>Steps 2 to 4: also what <c>sovrant provider add</c> asks in a terminal.</summary>
    internal async Task<bool> AddProviderAsync(string userId, CancellationToken ct, ProviderChoice? named = null)
    {
        while (true)
        {
            ask.Say("");
            var choice = named ?? await ask.ChooseAsync(Step(2, "Model provider"), ProviderCatalog.Choices(), c => c.Label, ct)
                .ConfigureAwait(false);
            // "Pick another provider" goes back to the whole list.
            named = null;
            if (choice is null)
                return Stopped();

            var address = choice.Address;
            while (!IsWebAddress(address))
            {
                address = await ask.AskAsync($"Address of {(choice.Kind == "Custom" ? "the provider" : choice.Kind)}", secret: false, ct)
                    .ConfigureAwait(false);
                if (address.Length == 0)
                    return Stopped();
                if (!IsWebAddress(address))
                    ask.Say("✗ The address must start with http:// or https://.");
            }

            var (next, key, model) = await KeyAndModelAsync(choice, address, ct).ConfigureAwait(false);
            if (next == OtherProvider)
                continue;
            if (model is null)
                return Stopped();

            var current = await SaveProviderAsync(userId, choice, address, key, model, makeCurrent: initial, ct).ConfigureAwait(false);
            if (initial)
                return await ReadyAsync(choice.Kind, model, ct).ConfigureAwait(false);
            ask.Say(current ? $"✓ Added {choice.Kind}." : $"✓ Added {choice.Kind}. To switch to it: sovrant provider use \"{choice.Kind}\"");
            return true;
        }
    }

    /// <summary>Steps 3 and 4. A null model means stop, unless the person asked for another provider.</summary>
    private async Task<(string? Next, string Key, string? Model)> KeyAndModelAsync(
        ProviderChoice choice, string address, CancellationToken ct)
    {
        var key = "";
        var askForKey = choice.NeedsKey;
        while (true)
        {
            if (askForKey)
            {
                ask.Say(Step(3, $"Key for {choice.Kind}"));
                key = await ask.AskAsync("API key (hidden, stored encrypted)", secret: true, ct).ConfigureAwait(false);
                if (key.Length == 0)
                    return (Stop, key, null);
                askForKey = false;
            }

            var list = await ProviderCatalog.ListModelsAsync(http, address, key, ct).ConfigureAwait(false);
            if (list.Outcome == ModelListOutcome.Listed)
            {
                if (key.Length > 0)
                    ask.Say($"✓ {choice.Kind} accepted the key.");
                var picked = await ask.ChooseAsync(
                    Step(4, "Model. Type to filter. Nothing is chosen for you."), list.Models, m => m, ct).ConfigureAwait(false);
                return (null, key, picked);
            }

            string? next;
            if (list.Outcome == ModelListOutcome.KeyRefused)
            {
                ask.Say($"✗ {choice.Kind} refused this key.");
                next = await ask.ChooseAsync("What next?", [EnterKeyAgain, OtherProvider, Stop], s => s, ct).ConfigureAwait(false);
                askForKey = next == EnterKeyAgain;
                if (askForKey)
                    continue;
            }
            else
            {
                ask.Say($"✗ Couldn't list models at {address}");
                if (!choice.NeedsKey)
                    ask.Say($"  Is {choice.Kind} running?");
                next = await ask.ChooseAsync("What next?", [Retry, TypeModel, OtherProvider, Stop], s => s, ct).ConfigureAwait(false);
                if (next == Retry)
                    continue;
                if (next == TypeModel)
                {
                    var typed = await ask.AskAsync("Model name", secret: false, ct).ConfigureAwait(false);
                    return (null, key, PreferenceValidation.IsValidModelName(typed) ? typed : null);
                }
            }
            return (next, key, null);
        }
    }

    /// <summary>
    /// The same rows the apps' setup screens write. The provider becomes the current one when asked, or when
    /// there is none. True when it is the current one.
    /// </summary>
    internal async Task<bool> SaveProviderAsync(
        string userId, ProviderChoice choice, string address, string key, string model, bool makeCurrent, CancellationToken ct)
    {
        var credentials = services.GetRequiredService<ICredentialStore>();
        var profiles = services.GetRequiredService<IProviderProfileStore>();
        var profileId = ProfileId(choice.Kind);
        var credentialId = $"provider.{profileId}.api_key";

        if (key.Length > 0)
        {
            await credentials.StoreAsync(credentialId, key, ct).ConfigureAwait(false);
        }

        var now = DateTimeOffset.UtcNow;
        var profile = new ProviderProfile(profileId, userId, choice.Kind, choice.Kind, address,
            DefaultModel: null, MaxTokens, credentialId, now, now);
        var existing = await profiles.GetAsync(profileId, ct).ConfigureAwait(false);
        if (existing is null)
            await profiles.CreateAsync(profile, ct).ConfigureAwait(false);
        else
            await profiles.UpdateAsync(profile with { CreatedAt = existing.CreatedAt }, ct).ConfigureAwait(false);

        var active = await services.GetRequiredService<IUserPreferenceStore>()
            .GetAsync(env("SOVRANT_USER_ID") ?? userId, UserPreferenceKeys.ActiveProviderProfileId, ct).ConfigureAwait(false);
        var current = makeCurrent || string.IsNullOrEmpty(active) || active == profileId
            || await profiles.GetAsync(active, ct).ConfigureAwait(false) is null;
        if (current)
        {
            if (key.Length > 0)
                await credentials.StoreAsync(CredentialKeys.LlmApiKey, key, ct).ConfigureAwait(false);
            await SavePickAsync(userId, profile, model, ct).ConfigureAwait(false);
        }
        else
        {
            await services.GetRequiredService<IUserPreferenceStore>()
                .SetAsync(env("SOVRANT_USER_ID") ?? userId, CliProviderSettings.ModelKey(profileId), model, ct).ConfigureAwait(false);
        }
        return current;
    }

    // ── A member picks what the workspace allows ─────────────────────────────

    private async Task<bool> PickAllowedAsync(string userId, CancellationToken ct)
    {
        var workspace = await services.GetRequiredService<IWorkspaceService>().GetPersonalAsync(userId, ct).ConfigureAwait(false);
        var allowed = await services.GetRequiredService<IProviderProfileStore>().ListUserAndWorkspaceAsync(
            userId, workspace?.WorkspaceId ?? WorkspaceIdentity.DefaultPersonalFor(userId),
            services.GetRequiredService<IWorkspaceSettingsStore>(), ct).ConfigureAwait(false);
        if (allowed.Count == 0)
        {
            ask.Say("Your workspace doesn't allow a model provider yet.");
            ask.Say("Ask an admin to add one under Admin → Providers.");
            return false;
        }

        ask.Say("");
        var profile = await ask.ChooseAsync(Step(2, "Model provider"), allowed, p => p.Name, ct).ConfigureAwait(false);
        if (profile is null)
            return Stopped();

        // The key stays with the workspace; it is used to list models and never shown.
        var key = await services.GetRequiredService<ICredentialStore>().RetrieveAsync(profile.CredentialId, ct).ConfigureAwait(false);
        var list = IsWebAddress(profile.BaseUrl)
            ? await ProviderCatalog.ListModelsAsync(http, profile.BaseUrl, key ?? "", ct).ConfigureAwait(false)
            : new ModelList(ModelListOutcome.Unavailable, []);
        var model = list.Outcome == ModelListOutcome.Listed
            ? await ask.ChooseAsync(Step(4, "Model. Type to filter. Nothing is chosen for you."), list.Models, m => m, ct)
                .ConfigureAwait(false)
            : await ask.AskAsync("Couldn't list the models. Model name", secret: false, ct).ConfigureAwait(false);
        if (model is null || !PreferenceValidation.IsValidModelName(model))
            return Stopped();

        await SavePickAsync(userId, profile, model, ct).ConfigureAwait(false);
        return await ReadyAsync(profile.Name, model, ct).ConfigureAwait(false);
    }

    // ── Saving ───────────────────────────────────────────────────────────────

    private async Task SavePickAsync(string userId, ProviderProfile profile, string model, CancellationToken ct)
    {
        var prefs = services.GetRequiredService<IUserPreferenceStore>();
        // SOVRANT_USER_ID decides whose settings the command line reads, so it also decides where they go.
        var owner = env("SOVRANT_USER_ID") ?? userId;
        await prefs.SetAsync(owner, UserPreferenceKeys.ActiveProviderProfileId, profile.ProfileId, ct).ConfigureAwait(false);
        await prefs.SetAsync(owner, UserPreferenceKeys.Provider, profile.ProviderKind, ct).ConfigureAwait(false);
        await prefs.SetAsync(owner, UserPreferenceKeys.Model, model, ct).ConfigureAwait(false);
        await prefs.SetAsync(owner, CliProviderSettings.ModelKey(profile.ProfileId), model, ct).ConfigureAwait(false);
        await prefs.SetAsync(owner, UserPreferenceKeys.MaxTokens, MaxTokens.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(profile.BaseUrl))
            await prefs.SetAsync(owner, UserPreferenceKeys.BaseUrl, profile.BaseUrl, ct).ConfigureAwait(false);
    }

    private async Task<bool> ReadyAsync(string provider, string model, CancellationToken ct)
    {
        // An admin's choice for the whole workspace wins over a person's own, so say so rather than "Ready".
        var forced = await services.GetRequiredService<IWorkspaceSettingsStore>()
            .GetGlobalAsync(WorkspaceSettingsKeys.ActiveProviderProfileId, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(forced)
            && await services.GetRequiredService<IProviderProfileStore>().GetAsync(forced, ct).ConfigureAwait(false) is { } profile
            && profile.ProviderKind != provider)
        {
            ask.Say($"Saved. Your workspace is set to use {profile.Name} for everyone, so that is what will be used.");
            return true;
        }

        ask.Say($"✓ Ready. {provider} · {model}");
        return true;
    }

    private string Step(int number, string what) => initial ? $"Step {number} of 4 · {what}" : what;

    private static bool IsWebAddress(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>The id the apps' setup screens give a provider of this kind, so setup updates it.</summary>
    private static string ProfileId(string kind)
    {
#pragma warning disable CA1308 // ids are lowercase slugs
        var slug = $"{kind}-{kind}".ToLowerInvariant();
#pragma warning restore CA1308
        return new string(slug.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
    }
}
