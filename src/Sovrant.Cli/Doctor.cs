using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Users;

namespace Sovrant.Cli;

/// <summary><c>sovrant doctor</c>: says what works and what to do about what doesn't.</summary>
internal sealed class Doctor(
    IServiceProvider services, HttpClient http, string userId, string signInKey, Func<string, string?> env, Action<string> say)
{
    private bool _failed;

    private void Ok(string line) => say($"✓ {line}");

    private void Problem(string line, string? fix = null)
    {
        _failed = true;
        say($"✗ {line}");
        if (fix is not null)
            say($"    {fix}");
    }

    /// <summary>Runs every check. False when any failed.</summary>
    internal async Task<bool> RunAsync(CancellationToken ct)
    {
        await CheckAccountAsync(ct).ConfigureAwait(false);
        CheckDatabase();
        await CheckProviderAsync(ct).ConfigureAwait(false);

        var tools = services.GetRequiredService<IToolRegistry>().GetDefinitions().Count;
        if (tools > 0)
            Ok($"{tools} tools loaded");
        else
            Problem("No tools loaded");
        return !_failed;
    }

    private async Task CheckAccountAsync(CancellationToken ct)
    {
        var users = services.GetRequiredService<IUserService>();
        var token = await services.GetRequiredService<ICredentialStore>().RetrieveAsync(signInKey, ct).ConfigureAwait(false);
        var signedIn = !string.IsNullOrEmpty(token)
            && await services.GetRequiredService<ITokenService>().ResolveAsync(token, ct).ConfigureAwait(false) is not null;
        var user = await users.GetAsync(userId, ct).ConfigureAwait(false);

        if (user is not null)
            Ok(signedIn && env("SOVRANT_USER_ID") is null ? $"Signed in as {user.Email}" : $"Using {user.Email}'s settings (not signed in)");
        else if (await services.GetRequiredService<IIdentityService>().IsFirstRunAsync(ct).ConfigureAwait(false))
            Problem("No account yet.", "Run 'sovrant init'.");
        else
            Problem("Not signed in.", "Run 'sovrant login'.");
    }

    private void CheckDatabase()
    {
        // Loading the runtime has already brought the database up to date; this asks whether it can be read.
        var health = services.GetRequiredService<IStorageProvider>().CheckHealth();
        if (health.Ok)
            Ok("Database up to date");
        else
            Problem($"Database: {health.Error}");
    }

    private async Task CheckProviderAsync(CancellationToken ct)
    {
        var config = services.GetRequiredService<SovrantConfig>();
        var profile = await CliProviderSettings.ActiveProfileAsync(services, userId, ct).ConfigureAwait(false);
        var name = profile?.Name ?? "The provider";
        var key = config.ApiKey
            ?? await services.GetRequiredService<ICredentialStore>().RetrieveAsync(Sovrant.Api.Auth.CredentialKeys.LlmApiKey, ct).ConfigureAwait(false);

        if (config.InactiveProviderReason is { } inactive)
        {
            Problem(inactive);
            say("- Model not checked");
            return;
        }

        var address = config.BaseUrl?.ToString() ?? (string.IsNullOrEmpty(key) ? null : "https://api.openai.com/v1");
        if (address is null)
        {
            Problem("No provider is set up.", "Run 'sovrant init'.");
            say("- Model not checked");
            return;
        }

        var list = await ProviderCatalog.ListModelsAsync(http, address, key ?? "", ct).ConfigureAwait(false);
        if (list.Outcome == ModelListOutcome.KeyRefused)
        {
            Problem($"{name} refused the key.", profile is null
                ? "Check LLM_API_KEY, or run 'sovrant init'."
                : $"Run 'sovrant provider add {Argument(profile.ProviderKind)}' to enter a new one.");
            say("- Model not checked");
            return;
        }
        if (list.Outcome == ModelListOutcome.Unavailable)
        {
            Problem($"{name} didn't list its models at {address}", "Check the address, and that the provider is running.");
            say("- Model not checked");
            return;
        }

        Ok($"{name} answers and accepts the key");
        if (string.IsNullOrEmpty(config.Model))
            Problem("No model chosen.", "Run 'sovrant' and type /model.");
        else if (list.Models.Contains(config.Model, StringComparer.Ordinal))
            Ok($"Model {config.Model} is available");
        else
            Problem($"Model {config.Model} isn't one of {name}'s models.", "Run 'sovrant' and type /model.");
    }

    private static string Argument(string kind)
    {
#pragma warning disable CA1308 // shown as it is typed
        var lower = kind.ToLowerInvariant();
#pragma warning restore CA1308
        return lower.Contains(' ', StringComparison.Ordinal) ? $"\"{lower}\"" : lower;
    }
}
