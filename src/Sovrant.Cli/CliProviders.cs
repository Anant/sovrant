using Microsoft.Extensions.DependencyInjection;
using Sovrant.Api.Auth;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Cli;

/// <summary>Choosing and managing providers and models, for <c>sovrant provider</c>, <c>/provider</c> and <c>/model</c>.</summary>
internal sealed class CliProviders(
    IServiceProvider services, ISetupPrompts ask, HttpClient http, string userId, Func<string, string?> env)
{
    private const string NoneAllowed = "Your workspace doesn't allow a model provider yet.\nAsk an admin to add one under Admin → Providers.";

    private IUserPreferenceStore Prefs => services.GetRequiredService<IUserPreferenceStore>();
    private IProviderProfileStore Profiles => services.GetRequiredService<IProviderProfileStore>();
    private ICredentialStore Credentials => services.GetRequiredService<ICredentialStore>();
    private SovrantConfig Config => services.GetRequiredService<SovrantConfig>();

    // ── What there is ────────────────────────────────────────────────────────

    /// <summary>The account these settings belong to, or null when the computer user has no account.</summary>
    private Task<User?> UserAsync(CancellationToken ct) => services.GetRequiredService<IUserService>().GetAsync(userId, ct);

    private async Task<bool> IsAdminAsync(CancellationToken ct)
        => string.Equals((await UserAsync(ct).ConfigureAwait(false))?.Role, "admin", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the apps would offer this account: the workspace's providers, and an admin's own.</summary>
    private async Task<IReadOnlyList<ProviderProfile>> AllowedAsync(CancellationToken ct)
    {
        var workspace = await services.GetRequiredService<IWorkspaceService>().GetPersonalAsync(userId, ct).ConfigureAwait(false);
        var allowed = (await Profiles.ListUserAndWorkspaceAsync(
            userId, workspace?.WorkspaceId ?? WorkspaceIdentity.DefaultPersonalFor(userId),
            services.GetRequiredService<IWorkspaceSettingsStore>(), ct).ConfigureAwait(false)).ToList();
        // An account that owns providers here but is not a member sees them too.
        if (await UserAsync(ct).ConfigureAwait(false) is null || await IsAdminAsync(ct).ConfigureAwait(false))
        {
            var own = await Profiles.ListAsync(userId, ct).ConfigureAwait(false);
            allowed.AddRange(own.Where(p => allowed.All(a => a.ProfileId != p.ProfileId)));
        }
        return allowed;
    }

    private async Task<string?> ModelOfAsync(ProviderProfile profile, bool current, CancellationToken ct)
    {
        if (current && !string.IsNullOrEmpty(Config.Model))
            return Config.Model;
        var saved = await Prefs.GetAsync(userId, CliProviderSettings.ModelKey(profile.ProfileId), ct).ConfigureAwait(false);
        return string.IsNullOrEmpty(saved) ? null : saved;
    }

    private async Task<ModelList> ModelsAsync(ProviderProfile profile, CancellationToken ct)
    {
        var address = profile.BaseUrl;
        if (!Uri.TryCreate(address, UriKind.Absolute, out _))
            return new(ModelListOutcome.Unavailable, []);
        var key = await Credentials.RetrieveAsync(profile.CredentialId, ct).ConfigureAwait(false);
        return await ProviderCatalog.ListModelsAsync(http, address, key ?? "", ct).ConfigureAwait(false);
    }

    // ── sovrant provider ─────────────────────────────────────────────────────

    internal async Task<bool> ListAsync(CancellationToken ct)
    {
        var allowed = await AllowedAsync(ct).ConfigureAwait(false);
        if (allowed.Count == 0)
        {
            ask.Say(await IsAdminAsync(ct).ConfigureAwait(false) ? "No providers yet. Add one with 'sovrant provider add'." : NoneAllowed);
            return true;
        }

        var active = await CliProviderSettings.ActiveProfileAsync(services, userId, ct).ConfigureAwait(false);
        var rows = new List<(bool Current, string Name, string Address, string Model)>();
        foreach (var p in allowed)
        {
            var current = p.ProfileId == active?.ProfileId;
            rows.Add((current, p.Name, p.BaseUrl, await ModelOfAsync(p, current, ct).ConfigureAwait(false) ?? "no model chosen yet"));
        }

        var name = Math.Max(4, rows.Max(r => r.Name.Length));
        var address = Math.Max(7, rows.Max(r => r.Address.Length));
        ask.Say($"  {"NAME".PadRight(name)}  {"ADDRESS".PadRight(address)}  MODEL");
        foreach (var r in rows)
            ask.Say($"{(r.Current ? '*' : ' ')} {r.Name.PadRight(name)}  {r.Address.PadRight(address)}  {r.Model}");
        return true;
    }

    /// <summary>Adds a provider: by asking, or from options when there is no terminal.</summary>
    internal async Task<bool> AddAsync(string? kind, string? address, string? key, string? model, bool canAsk, CancellationToken ct)
    {
        var user = await UserAsync(ct).ConfigureAwait(false);
        if (user is null)
        {
            ask.Say("Run 'sovrant login' first, or 'sovrant init' on a new computer.");
            return false;
        }
        if (!string.Equals(user.Role, "admin", StringComparison.OrdinalIgnoreCase))
        {
            ask.Say("Only admins can add providers. 'sovrant provider list' shows yours.");
            return false;
        }

        var setup = new FirstRunSetup(services, ask, http, ServerSignOut.SessionTokenKey, env, initial: false);
        var choice = ProviderCatalog.Choices().FirstOrDefault(c => c.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));
        // At a terminal, whatever the options leave out is asked for.
        if (canAsk && key is null && model is null && (kind is null || choice is not null))
        {
            var named = choice is not null && address is not null ? choice with { Address = address } : choice;
            return await setup.AddProviderAsync(user.UserId, ct, named).ConfigureAwait(false);
        }
        if (choice is null)
        {
            ask.Say($"Name the kind of provider: {string.Join(", ", ProviderCatalog.Choices().Select(c => c.Kind))}.");
            return false;
        }
        var url = address ?? choice.Address;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            ask.Say("Give its address with --address, starting with http:// or https://.");
            return false;
        }
        var secret = key?.Trim() ?? "";
        if (choice.NeedsKey && secret.Length == 0)
        {
            ask.Say($"{choice.Kind} needs a key. Pipe it in with --key-stdin.");
            return false;
        }

        var list = await ProviderCatalog.ListModelsAsync(http, url, secret, ct).ConfigureAwait(false);
        if (list.Outcome == ModelListOutcome.KeyRefused)
        {
            ask.Say($"✗ {choice.Kind} refused this key. Nothing was added.");
            return false;
        }
        // No model is chosen for the person.
        if (!IsKnownModel(list, model, choice.Kind, "Give the model with --model."))
            return false;

        var current = await setup.SaveProviderAsync(user.UserId, choice, url, secret, model!, makeCurrent: false, ct).ConfigureAwait(false);
        ask.Say(current ? $"✓ Added {choice.Kind}." : $"✓ Added {choice.Kind}. To switch to it: sovrant provider use \"{choice.Kind}\"");
        return true;
    }

    private bool IsKnownModel(ModelList list, string? model, string provider, string missing)
    {
        if (string.IsNullOrEmpty(model) || !PreferenceValidation.IsValidModelName(model))
        {
            ask.Say(missing);
            return false;
        }
        if (list.Outcome != ModelListOutcome.Listed || list.Models.Contains(model, StringComparer.Ordinal))
            return true;

        var near = list.Models.FirstOrDefault(m => m.Contains(model, StringComparison.OrdinalIgnoreCase));
        ask.Say($"'{model}' isn't one of {provider}'s models." + (near is null ? "" : $" Did you mean {near}?"));
        return false;
    }

    /// <summary>Switches to a provider, asking for a model when none is known for it.</summary>
    internal async Task<bool> UseAsync(string name, string? model, bool canAsk, CancellationToken ct)
    {
        var allowed = await AllowedAsync(ct).ConfigureAwait(false);
        var profile = allowed.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            ask.Say(allowed.Count == 0 ? NoneAllowed : $"No provider called '{name}'. Yours: {string.Join(", ", allowed.Select(p => p.Name))}.");
            return false;
        }
        return await SwitchAsync(profile, model, canAsk, ct).ConfigureAwait(false);
    }

    /// <summary><c>/provider</c>: a list to pick from.</summary>
    internal async Task<bool> PickProviderAsync(bool canAsk, CancellationToken ct)
    {
        if (!canAsk)
            return await ListAsync(ct).ConfigureAwait(false);

        var allowed = await AllowedAsync(ct).ConfigureAwait(false);
        if (allowed.Count == 0)
            return await ListAsync(ct).ConfigureAwait(false);

        var active = await CliProviderSettings.ActiveProfileAsync(services, userId, ct).ConfigureAwait(false);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in allowed)
        {
            var current = p.ProfileId == active?.ProfileId;
            var model = await ModelOfAsync(p, current, ct).ConfigureAwait(false) ?? "no model chosen yet";
            labels[p.ProfileId] = $"{p.Name}  {model}{(current ? "  current" : "")}";
        }
        var picked = await ask.ChooseAsync("Provider", allowed, p => labels[p.ProfileId], ct).ConfigureAwait(false);
        return picked is null || await SwitchAsync(picked, model: null, canAsk, ct).ConfigureAwait(false);
    }

    private async Task<bool> SwitchAsync(ProviderProfile profile, string? model, bool canAsk, CancellationToken ct)
    {
        var forced = await services.GetRequiredService<IWorkspaceSettingsStore>()
            .GetGlobalAsync(WorkspaceSettingsKeys.ActiveProviderProfileId, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(forced) && forced != profile.ProfileId)
        {
            ask.Say("Your workspace is set to use one provider for everyone, so it can't be switched.");
            return false;
        }

        var saved = await Prefs.GetAsync(userId, CliProviderSettings.ModelKey(profile.ProfileId), ct).ConfigureAwait(false);
        if (model is not null)
        {
            var list = await ModelsAsync(profile, ct).ConfigureAwait(false);
            if (!IsKnownModel(list, model, profile.Name, "That isn't a model name."))
                return false;
        }
        else if (!string.IsNullOrEmpty(saved))
        {
            model = saved;
        }
        else if (canAsk)
        {
            model = await ChooseModelAsync(profile, current: null, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(model))
        {
            ask.Say(canAsk ? "Nothing changed." : $"No model chosen for {profile.Name} yet. Give one with --model.");
            return false;
        }

        await SaveAsync(profile, model, ct).ConfigureAwait(false);
        ask.Say($"✓ Now using {profile.Name} · {model}.");
        return true;
    }

    internal async Task<bool> RemoveAsync(string name, CancellationToken ct)
    {
        if (!await IsAdminAsync(ct).ConfigureAwait(false))
        {
            ask.Say("Only admins can remove providers. 'sovrant provider list' shows yours.");
            return false;
        }
        var profile = (await AllowedAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (profile is null)
        {
            ask.Say($"No provider called '{name}'.");
            return false;
        }

        var answer = await ask.AskAsync($"Remove {profile.Name} and its key? [y/N]", secret: false, ct).ConfigureAwait(false);
        if (!answer.Equals("y", StringComparison.OrdinalIgnoreCase))
        {
            ask.Say("Nothing changed.");
            return true;
        }

        var key = await Credentials.RetrieveAsync(profile.CredentialId, ct).ConfigureAwait(false);
        await Profiles.DeleteAsync(profile.ProfileId, ct).ConfigureAwait(false);
        await Credentials.DeleteAsync(profile.CredentialId, ct).ConfigureAwait(false);
        // Setup also keeps a copy of the current provider's key under the shared name.
        if (!string.IsNullOrEmpty(key) && key == await Credentials.RetrieveAsync(CredentialKeys.LlmApiKey, ct).ConfigureAwait(false))
            await Credentials.DeleteAsync(CredentialKeys.LlmApiKey, ct).ConfigureAwait(false);

        await Prefs.DeleteAsync(userId, CliProviderSettings.ModelKey(profile.ProfileId), ct).ConfigureAwait(false);
        if (await Prefs.GetAsync(userId, UserPreferenceKeys.ActiveProviderProfileId, ct).ConfigureAwait(false) == profile.ProfileId)
        {
            foreach (var pref in new[] { UserPreferenceKeys.ActiveProviderProfileId, UserPreferenceKeys.Provider, UserPreferenceKeys.BaseUrl, UserPreferenceKeys.Model })
                await Prefs.DeleteAsync(userId, pref, ct).ConfigureAwait(false);
        }
        ask.Say("✓ Removed.");
        if (await CliProviderSettings.ActiveProfileAsync(services, userId, ct).ConfigureAwait(false) is null
            && (await AllowedAsync(ct).ConfigureAwait(false)).Count > 0)
        {
            ask.Say("Choose another with 'sovrant provider use <name>'.");
        }
        return true;
    }

    // ── /model ───────────────────────────────────────────────────────────────

    internal async Task ModelAsync(string wanted, bool canAsk, CancellationToken ct)
    {
        var profile = await CliProviderSettings.ActiveProfileAsync(services, userId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            ask.Say($"Active model: {(string.IsNullOrEmpty(Config.Model) ? "none" : Config.Model)}");
            ask.Say("There's no saved provider to list models from. Run 'sovrant init' to set one up.");
            return;
        }

        string? model;
        if (wanted.Length > 0)
        {
            var list = await ModelsAsync(profile, ct).ConfigureAwait(false);
            if (!IsKnownModel(list, wanted, profile.Name, "That isn't a model name."))
                return;
            model = wanted;
        }
        else if (canAsk)
        {
            model = await ChooseModelAsync(profile, Config.Model, ct).ConfigureAwait(false);
        }
        else
        {
            ask.Say($"Active model: {(string.IsNullOrEmpty(Config.Model) ? "none" : Config.Model)}");
            return;
        }
        if (string.IsNullOrEmpty(model))
            return;

        await SaveAsync(profile, model, ct).ConfigureAwait(false);
        ask.Say($"✓ Now using {model}. The chat so far is kept.");
    }

    private async Task<string?> ChooseModelAsync(ProviderProfile profile, string? current, CancellationToken ct)
    {
        var list = await ModelsAsync(profile, ct).ConfigureAwait(false);
        if (list.Outcome != ModelListOutcome.Listed)
        {
            ask.Say($"✗ Couldn't list {profile.Name}'s models. Name one with /model <name>.");
            return null;
        }
        var ordered = list.Models.OrderByDescending(m => m == current).ToList();
        return await ask.ChooseAsync(
            $"Model for {profile.Name}. Type to filter, Enter to pick, Esc to keep.", ordered,
            m => m == current ? $"{m}  current" : m, ct).ConfigureAwait(false);
    }

    /// <summary>Saves the choice where the apps read it, and applies it to this run.</summary>
    private async Task SaveAsync(ProviderProfile profile, string model, CancellationToken ct)
    {
        await Prefs.SetAsync(userId, UserPreferenceKeys.ActiveProviderProfileId, profile.ProfileId, ct).ConfigureAwait(false);
        await Prefs.SetAsync(userId, UserPreferenceKeys.Provider, profile.ProviderKind, ct).ConfigureAwait(false);
        await Prefs.SetAsync(userId, UserPreferenceKeys.Model, model, ct).ConfigureAwait(false);
        await Prefs.SetAsync(userId, CliProviderSettings.ModelKey(profile.ProfileId), model, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(profile.BaseUrl))
            await Prefs.SetAsync(userId, UserPreferenceKeys.BaseUrl, profile.BaseUrl, ct).ConfigureAwait(false);

        // The previous provider's key must not follow to the new address.
        var permissionMode = Config.PermissionMode;
        Config.ApiKey = "";
        await services.ApplyUserPreferencesForUserAsync(userId, ct).ConfigureAwait(false);
        Config.PermissionMode = permissionMode;
        Config.Model = model;
        await CliProviderSettings.KeepKeyFromLocalProviderAsync(services, userId, ct).ConfigureAwait(false);
    }
}
