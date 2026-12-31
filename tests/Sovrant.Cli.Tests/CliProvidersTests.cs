using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Api.Auth;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Storage;
using Sovrant.Tools;

namespace Sovrant.Cli.Tests;

/// <summary><c>sovrant provider</c> and <c>/model</c>.</summary>
public sealed class CliProvidersTests : IAsyncLifetime
{
    private const string Password = "correct horse battery";

    private readonly string _folder = Directory.CreateTempSubdirectory("sovrant-cli-").FullName;
    private readonly Script _script = new();
    private readonly SovrantConfig _config = new();
    private ServiceProvider _services = null!;
    private HttpClient _http = null!;
    private string _admin = "";

    public async ValueTask InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddSovrantRuntime(_config, BootstrapConfigLoader.Load([]) with
        {
            DbPath = Path.Combine(_folder, "sovrant.db"),
            KeystorePath = Path.Combine(_folder, ".keystore"),
        });
        services.AddSovrantTools();
        _services = services.BuildServiceProvider();
        _http = new HttpClient(new FakeProvider());
        await Get<IStorageProvider>().InitializeAsync(TestContext.Current.CancellationToken);
        _admin = (await Get<IIdentityService>().RegisterAsync("a@example.test", Password, ct: TestContext.Current.CancellationToken)).UserId!;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_second_provider_is_added_without_switching_and_then_used_with_its_own_key()
    {
        Assert.True(await AddAsync("openrouter", "sk-router", "model-a"));
        Assert.True(await AddAsync("openai", "sk-openai", "model-b"));
        Assert.Equal("model-a", await PrefAsync(UserPreferenceKeys.Model));

        Assert.True(await Providers().UseAsync("OpenAI", model: null, canAsk: false, TestContext.Current.CancellationToken));

        Assert.Equal("model-b", _config.Model);
        Assert.Equal("sk-openai", _config.ApiKey);
        Assert.Equal(new Uri("https://api.openai.com/v1"), _config.BaseUrl);
    }

    [Fact]
    public async Task A_provider_on_this_computer_is_not_sent_the_saved_key()
    {
        await AddAsync("openrouter", "sk-router", "model-a");
        await AddAsync("ollama", null, "model-b");

        await Providers().UseAsync("Ollama", model: null, canAsk: false, TestContext.Current.CancellationToken);

        Assert.Equal("no-key", _config.ApiKey);
    }

    [Fact]
    public async Task An_unknown_model_is_not_saved()
    {
        await AddAsync("openrouter", "sk-router", "model-a");

        await Providers().ModelAsync("model", canAsk: false, TestContext.Current.CancellationToken);

        Assert.Equal("model-a", await PrefAsync(UserPreferenceKeys.Model));
        Assert.Contains("'model' isn't one of OpenRouter's models. Did you mean model-a?", _script.Said);
    }

    [Fact]
    public async Task Removing_a_provider_removes_its_key()
    {
        await AddAsync("openrouter", "sk-router", "model-a");
        _script.Answer = "y";

        Assert.True(await Providers().RemoveAsync("OpenRouter", TestContext.Current.CancellationToken));

        Assert.Null(await Get<ICredentialStore>().RetrieveAsync(CredentialKeys.LlmApiKey, TestContext.Current.CancellationToken));
        Assert.Null(await PrefAsync(UserPreferenceKeys.ActiveProviderProfileId));
    }

    [Fact]
    public async Task After_removing_the_current_provider_another_can_be_switched_to()
    {
        await AddAsync("openrouter", "sk-router", "model-a");
        await AddAsync("openai", "sk-openai", "model-b");
        _script.Answer = "y";
        await Providers().RemoveAsync("OpenRouter", TestContext.Current.CancellationToken);
        _config.DeactivateProvider(CliProviderSettings.NoneChosenMessage);

        await Providers().UseAsync("OpenAI", model: null, canAsk: false, TestContext.Current.CancellationToken);

        Assert.Null(_config.InactiveProviderReason);
        Assert.Equal("sk-openai", _config.ApiKey);
    }

    [Fact]
    public async Task A_member_cannot_add_a_provider()
    {
        var identity = Get<IIdentityService>();
        await identity.SetRegistrationOpenAsync(true, TestContext.Current.CancellationToken);
        await identity.SetApprovalRequiredAsync(false, TestContext.Current.CancellationToken);
        var member = (await identity.RegisterAsync("m@example.test", Password, ct: TestContext.Current.CancellationToken)).UserId!;

        Assert.False(await Providers(member).AddAsync("openai", null, "sk-x", "model-a", canAsk: false, TestContext.Current.CancellationToken));

        Assert.Contains("Only admins can add providers. 'sovrant provider list' shows yours.", _script.Said);
    }

    private Task<bool> AddAsync(string kind, string? key, string model)
        => Providers().AddAsync(kind, null, key, model, canAsk: false, TestContext.Current.CancellationToken);

    private CliProviders Providers(string? user = null) => new(_services, _script, _http, user ?? _admin, _ => null);

    private T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    private Task<string?> PrefAsync(string key)
        => Get<IUserPreferenceStore>().GetAsync(_admin, key, TestContext.Current.CancellationToken);

    private sealed class Script : ISetupPrompts
    {
        public List<string> Said { get; } = [];
        public string Answer { get; set; } = "";

        public void Say(string line) => Said.Add(line);

        public Task<string> AskAsync(string label, bool secret, CancellationToken ct) => Task.FromResult(Answer);

        public Task<T?> ChooseAsync<T>(string title, IReadOnlyList<T> choices, Func<T, string> label, CancellationToken ct)
            where T : class => Task.FromResult<T?>(null);
    }

    private sealed class FakeProvider : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"id":"model-a"},{"id":"model-b"}]}"""),
            });
    }
}
