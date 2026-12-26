using Microsoft.Extensions.DependencyInjection;
using Sovrant.Api.Auth;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Storage;
using Sovrant.Tools;

namespace Sovrant.Cli.Tests;

public sealed class CliProviderSettingsTests : IAsyncLifetime
{
    private const string SavedAddress = "http://127.0.0.1:9/v1";
    private const string SignInKey = "test.cli.token";

    private readonly string _folder = Directory.CreateTempSubdirectory("sovrant-cli-").FullName;
    private ServiceProvider _services = null!;
    private SovrantConfig _config = null!;

    public async ValueTask InitializeAsync()
    {
        _config = new SovrantConfig();
        var services = new ServiceCollection();
        services.AddSovrantRuntime(_config, BootstrapConfigLoader.Load([]) with
        {
            DbPath = Path.Combine(_folder, "sovrant.db"),
            KeystorePath = Path.Combine(_folder, ".keystore"),
        });
        services.AddSovrantTools();
        _services = services.BuildServiceProvider();
        await Get<IStorageProvider>().InitializeAsync(TestContext.Current.CancellationToken);
        await Get<ICredentialStore>().StoreAsync(CredentialKeys.LlmApiKey, "sk-saved", TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task The_only_account_with_a_provider_is_used_without_signing_in()
    {
        await AccountWithProviderAsync("a@example.test", "model-a");

        await InitializeCliAsync();

        Assert.Equal(new Uri(SavedAddress), _config.BaseUrl);
        Assert.Equal("model-a", _config.Model);
    }

    [Fact]
    public async Task With_several_accounts_the_saved_key_is_not_sent()
    {
        await AccountWithProviderAsync("a@example.test", "model-a");
        await AccountWithProviderAsync("b@example.test", "model-b");

        await InitializeCliAsync();

        Assert.Equal(CliProviderSettings.SignInMessage, _config.InactiveProviderReason);
        Assert.Empty(await Get<IAuthProvider>().GetAuthHeaderAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_signed_in_account_decides()
    {
        await AccountWithProviderAsync("a@example.test", "model-a");
        var token = await AccountWithProviderAsync("b@example.test", "model-b");
        await Get<ICredentialStore>().StoreAsync(SignInKey, token, TestContext.Current.CancellationToken);

        await InitializeCliAsync();

        Assert.Equal("model-b", _config.Model);
        Assert.Null(_config.InactiveProviderReason);
    }

    [Fact]
    public async Task An_account_does_not_bring_its_permission_mode()
    {
        await AccountWithProviderAsync("a@example.test", "model-a");
        await Get<IUserPreferenceStore>().SetAsync(
            "a@example.test", UserPreferenceKeys.PermissionMode, nameof(PermissionMode.BypassPermissions), TestContext.Current.CancellationToken);

        await InitializeCliAsync();

        Assert.Equal(PermissionMode.Default, _config.PermissionMode);
    }

    [Fact]
    public async Task A_key_with_no_saved_provider_is_used_as_before()
    {
        await InitializeCliAsync();

        Assert.Null(_config.InactiveProviderReason);
        Assert.Equal("sk-saved", await Get<IAuthProvider>().GetAuthHeaderAsync(TestContext.Current.CancellationToken));
    }

    private T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    // No environment variables, so a developer's own LLM settings don't reach the test.
    private Task InitializeCliAsync()
        => CliProviderSettings.InitializeAsync(_services, SignInKey, TestContext.Current.CancellationToken, _ => null);

    /// <summary>Registers an account with a provider, as Web and Desktop setup do, and returns its token.</summary>
    private async Task<string> AccountWithProviderAsync(string email, string model)
    {
        var ct = TestContext.Current.CancellationToken;
        var identity = Get<IIdentityService>();
        await identity.SetRegistrationOpenAsync(true, ct);
        await identity.SetApprovalRequiredAsync(false, ct);
        var account = await identity.RegisterAsync(email, "Passw0rd!Long123", ct: ct);
        var userId = account.UserId!;
        var now = DateTimeOffset.UtcNow;
        await Get<IProviderProfileStore>().CreateAsync(new ProviderProfile(
            ProfileId: "profile-" + email, UserId: userId, Name: "Custom", ProviderKind: "custom",
            BaseUrl: SavedAddress, DefaultModel: model, MaxTokens: null,
            CredentialId: CredentialKeys.LlmApiKey, CreatedAt: now, UpdatedAt: now), ct);
        await Get<IUserPreferenceStore>().SetAsync(userId, UserPreferenceKeys.ActiveProviderProfileId, "profile-" + email, ct);
        return account.Token!;
    }
}
