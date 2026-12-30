using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Api.Types;
using Sovrant.Runtime;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using Sovrant.Tools;

namespace Sovrant.Cli.Tests;

/// <summary><c>sovrant doctor</c> and signing in from the chat.</summary>
public sealed class DoctorTests : IAsyncLifetime
{
    private const string SignInKey = "test.cli.token";
    private const string Password = "correct horse battery";

    private readonly string _folder = Directory.CreateTempSubdirectory("sovrant-cli-").FullName;
    private readonly SovrantConfig _config = new();
    private readonly List<string> _said = [];
    private HttpStatusCode _status = HttpStatusCode.OK;
    private ServiceProvider _services = null!;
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
        _services.GetRequiredService<IToolRegistry>().Register(
            new ToolDefinition("Echo", JsonSerializer.SerializeToElement(new { type = "object" })),
            (_, _) => Task.FromResult(""));
        await _services.GetRequiredService<IStorageProvider>().InitializeAsync(TestContext.Current.CancellationToken);
        _admin = (await _services.GetRequiredService<IIdentityService>()
            .RegisterAsync("a@example.test", Password, ct: TestContext.Current.CancellationToken)).UserId!;
        _config.BaseUrl = new Uri("http://127.0.0.1:9/v1");
        _config.ApiKey = "sk-x";
        _config.Model = "model-a";
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task All_well()
    {
        Assert.True(await RunAsync());

        Assert.Contains("✓ Database up to date", _said);
        Assert.Contains("✓ Model model-a is available", _said);
    }

    [Fact]
    public async Task A_refused_key_fails_and_leaves_the_model_unchecked()
    {
        _status = HttpStatusCode.Unauthorized;

        Assert.False(await RunAsync());

        Assert.Contains("✗ The provider refused the key.", _said);
        Assert.Contains("- Model not checked", _said);
    }

    [Fact]
    public async Task An_unknown_model_fails()
    {
        _config.Model = "model-z";

        Assert.False(await RunAsync());

        Assert.Contains("✗ Model model-z isn't one of The provider's models.", _said);
    }

    [Fact]
    public async Task With_several_accounts_the_chat_asks_to_sign_in()
    {
        _config.DeactivateProvider(CliProviderSettings.SignInMessage);
        var ask = new Script("a@example.test", Password);

        var id = await CliSignIn.ForChatAsync(_services, ask, SignInKey, TestContext.Current.CancellationToken);

        Assert.Equal(_admin, id);
        // This account has no provider of its own, so nothing is sent anywhere.
        Assert.Equal(CliProviderSettings.NoneChosenMessage, _config.InactiveProviderReason);
    }

    [Fact]
    public async Task Skipping_sign_in_leaves_the_provider_off()
    {
        _config.DeactivateProvider(CliProviderSettings.SignInMessage);

        Assert.Null(await CliSignIn.ForChatAsync(_services, new Script(""), SignInKey, TestContext.Current.CancellationToken));

        Assert.Equal(CliProviderSettings.SignInMessage, _config.InactiveProviderReason);
    }

    private async Task<bool> RunAsync()
    {
        using var http = new HttpClient(new FakeProvider(() => _status));
        return await new Doctor(_services, http, _admin, SignInKey, _ => null, _said.Add)
            .RunAsync(TestContext.Current.CancellationToken);
    }

    private sealed class Script(params string[] answers) : ISetupPrompts
    {
        private readonly Queue<string> _answers = new(answers);

        public void Say(string line) { }

        public Task<string> AskAsync(string label, bool secret, CancellationToken ct) => Task.FromResult(_answers.Dequeue());

        public Task<T?> ChooseAsync<T>(string title, IReadOnlyList<T> choices, Func<T, string> label, CancellationToken ct)
            where T : class => Task.FromResult<T?>(null);
    }

    private sealed class FakeProvider(Func<HttpStatusCode> status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status()) { Content = new StringContent("""{"data":[{"id":"model-a"}]}""") });
    }
}
