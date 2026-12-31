using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Api.Auth;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Users;
using Sovrant.Tools;

namespace Sovrant.Cli.Tests;

/// <summary><c>sovrant init</c>, answered by a script.</summary>
public sealed class FirstRunSetupTests : IAsyncLifetime
{
    private const string SignInKey = "test.cli.token";
    private const string Password = "correct horse battery";

    private readonly string _folder = Directory.CreateTempSubdirectory("sovrant-cli-").FullName;
    private readonly Script _script = new();
    private readonly FakeProvider _provider = new();
    private ServiceProvider _services = null!;

    public async ValueTask InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddSovrantRuntime(new SovrantConfig(), BootstrapConfigLoader.Load([]) with
        {
            DbPath = Path.Combine(_folder, "sovrant.db"),
            KeystorePath = Path.Combine(_folder, ".keystore"),
        });
        services.AddSovrantTools();
        _services = services.BuildServiceProvider();
        await Get<IStorageProvider>().InitializeAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task An_empty_computer_gets_an_admin_account_and_the_chosen_model()
    {
        _script.Answers("a@example.test", Password, Password, "OpenRouter", "sk-good", "model-b");

        Assert.True(await RunAsync());

        var user = Assert.Single(await Get<IUserService>().ListAsync(ct: TestContext.Current.CancellationToken));
        Assert.Equal("admin", user.Role);
        Assert.Equal("model-b", await PrefAsync(user.UserId, UserPreferenceKeys.Model));
        var profile = Assert.Single(await Get<IProviderProfileStore>().ListAsync(user.UserId, TestContext.Current.CancellationToken));
        Assert.Equal(profile.ProfileId, await PrefAsync(user.UserId, UserPreferenceKeys.ActiveProviderProfileId));
        Assert.Equal("sk-good", await SecretAsync(profile.CredentialId));
        Assert.NotNull(await SecretAsync(SignInKey));
        Assert.Contains("✓ Ready. OpenRouter · model-b", _script.Said);
    }

    [Fact]
    public async Task A_refused_key_is_not_saved()
    {
        _script.Answers("a@example.test", Password, Password, "OpenRouter", "sk-bad", "Stop");

        Assert.False(await RunAsync());

        Assert.Contains("✗ OpenRouter refused this key.", _script.Said);
        Assert.Null(await SecretAsync(CredentialKeys.LlmApiKey));
        var user = Assert.Single(await Get<IUserService>().ListAsync(ct: TestContext.Current.CancellationToken));
        Assert.Empty(await Get<IProviderProfileStore>().ListAsync(user.UserId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Stopping_at_the_model_list_saves_no_provider()
    {
        _script.Answers("a@example.test", Password, Password, "OpenRouter", "sk-good", null);

        Assert.False(await RunAsync());

        Assert.Null(await SecretAsync(CredentialKeys.LlmApiKey));
    }

    [Fact]
    public async Task A_member_is_told_when_the_workspace_allows_no_provider()
    {
        var identity = Get<IIdentityService>();
        await identity.RegisterAsync("admin@example.test", Password, ct: TestContext.Current.CancellationToken);
        await identity.SetRegistrationOpenAsync(true, TestContext.Current.CancellationToken);
        await identity.SetApprovalRequiredAsync(false, TestContext.Current.CancellationToken);
        await identity.RegisterAsync("member@example.test", Password, ct: TestContext.Current.CancellationToken);
        _script.Answers("member@example.test", Password);

        Assert.False(await RunAsync());

        Assert.Contains("Ask an admin to add one under Admin → Providers.", _script.Said);
    }

    private async Task<bool> RunAsync()
    {
        using var http = new HttpClient(_provider, disposeHandler: false);
        return await new FirstRunSetup(_services, _script, http, SignInKey, _ => null)
            .RunAsync(TestContext.Current.CancellationToken);
    }

    private T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    private Task<string?> PrefAsync(string user, string key)
        => Get<IUserPreferenceStore>().GetAsync(user, key, TestContext.Current.CancellationToken);

    private Task<string?> SecretAsync(string key)
        => Get<ICredentialStore>().RetrieveAsync(key, TestContext.Current.CancellationToken);

    /// <summary>Answers each question in turn. In a list, the answer is the start of a label, and null is Esc.</summary>
    private sealed class Script : ISetupPrompts
    {
        private readonly Queue<string?> _answers = new();

        public List<string> Said { get; } = [];

        public void Answers(params string?[] answers)
        {
            foreach (var answer in answers)
                _answers.Enqueue(answer);
        }

        public void Say(string line) => Said.Add(line);

        public Task<string> AskAsync(string label, bool secret, CancellationToken ct)
            => Task.FromResult(_answers.Dequeue()!);

        public Task<T?> ChooseAsync<T>(string title, IReadOnlyList<T> choices, Func<T, string> label, CancellationToken ct)
            where T : class
        {
            var answer = _answers.Dequeue();
            return Task.FromResult(answer is null ? null : choices.First(c => label(c).StartsWith(answer, StringComparison.Ordinal)));
        }
    }

    /// <summary>Stands in for OpenRouter: one key works.</summary>
    private sealed class FakeProvider : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(request.Headers.Authorization?.Parameter == "sk-good"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"model-b"},{"id":"model-a"}]}""") }
                : new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }
}
