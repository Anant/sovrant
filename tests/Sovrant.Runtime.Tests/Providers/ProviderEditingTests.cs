using System.Net;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Runtime.Tests.Providers;

public sealed class ProviderEditingTests
{
    private static ProviderProfile Profile(string id = "openai-prod") => new(
        id, "u1", "OpenAI", "OpenAI", "https://api.openai.com/v1", null, 32000,
        $"provider.{id}.api_key", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task Save_Changes_Name_And_Address_And_Keeps_The_Key_When_Blank()
    {
        var profiles = new Profiles(Profile());
        var creds = new Credentials { ["provider.openai-prod.api_key"] = "sk-old" };

        var r = await ProviderEditing.SaveAsync(profiles, creds, new ProviderEdit("openai-prod", "  OpenAI (team) ", "https://proxy.example.com/v1", "  "));

        Assert.True(r.Saved);
        var saved = (await profiles.GetAsync("openai-prod"))!;
        Assert.Equal("OpenAI (team)", saved.Name);
        Assert.Equal("https://proxy.example.com/v1", saved.BaseUrl);
        Assert.Equal("sk-old", creds["provider.openai-prod.api_key"]);
        Assert.Equal("openai-prod", saved.ProfileId); // ids never change
        Assert.True(saved.UpdatedAt > DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task Save_Replaces_The_Key_Only_When_One_Is_Given()
    {
        var profiles = new Profiles(Profile());
        var creds = new Credentials { ["provider.openai-prod.api_key"] = "sk-old" };

        await ProviderEditing.SaveAsync(profiles, creds, new ProviderEdit("openai-prod", "OpenAI", "https://api.openai.com/v1", " sk-new "));

        Assert.Equal("sk-new", creds["provider.openai-prod.api_key"]);
    }

    [Theory]
    [InlineData("", "https://x.example.com", "name")]
    [InlineData("OpenAI", "ftp://x.example.com", "address")]
    [InlineData("OpenAI", "not a url", "address")]
    public async Task Save_Refuses_Bad_Input_And_Changes_Nothing(string name, string url, string what)
    {
        var profiles = new Profiles(Profile());
        var creds = new Credentials { ["provider.openai-prod.api_key"] = "sk-old" };

        var r = await ProviderEditing.SaveAsync(profiles, creds, new ProviderEdit("openai-prod", name, url, "sk-new"));

        Assert.False(r.Saved);
        Assert.Contains(what, r.Problem!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("OpenAI", (await profiles.GetAsync("openai-prod"))!.Name);
        Assert.Equal("sk-old", creds["provider.openai-prod.api_key"]); // a refused form must not store the new key
    }

    [Fact]
    public async Task Save_Allows_An_Empty_Address_For_Providers_That_Need_None()
    {
        var profiles = new Profiles(Profile());
        var r = await ProviderEditing.SaveAsync(profiles, new Credentials(), new ProviderEdit("openai-prod", "Azure", ""));
        Assert.True(r.Saved);
    }

    [Fact]
    public async Task Save_Reports_A_Provider_That_Was_Deleted_Meanwhile()
    {
        var r = await ProviderEditing.SaveAsync(new Profiles(), new Credentials(), new ProviderEdit("gone", "X", "https://x.example.com"));
        Assert.False(r.Saved);
        Assert.Contains("no longer exists", r.Problem!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Availability_Round_Trips_And_Touches_Only_This_Provider()
    {
        var settings = new Settings();
        await settings.SetAsync("eng", WorkspaceSettingsKeys.EnabledProviderProfileIds, "other,openai-prod");
        await settings.SetAsync("mkt", WorkspaceSettingsKeys.EnabledProviderProfileIds, "other");
        await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.PersonalDefaultProfileIds, "other");

        var before = await ProviderEditing.GetAvailabilityAsync(settings, "openai-prod", ["eng", "mkt"]);
        Assert.Equal(["eng"], before.TeamWorkspaceIds);
        Assert.False(before.InPersonalDefaultSet);

        await ProviderEditing.SetAvailabilityAsync(settings, "openai-prod", ["eng", "mkt"],
            new ProviderAvailability(new HashSet<string> { "mkt" }, true));

        var after = await ProviderEditing.GetAvailabilityAsync(settings, "openai-prod", ["eng", "mkt"]);
        Assert.Equal(["mkt"], after.TeamWorkspaceIds);
        Assert.True(after.InPersonalDefaultSet);
        Assert.Equal("other", await settings.GetAsync("eng", WorkspaceSettingsKeys.EnabledProviderProfileIds)); // the other provider stays on
        Assert.Equal("other,openai-prod", await settings.GetAsync("mkt", WorkspaceSettingsKeys.EnabledProviderProfileIds));
    }

    [Fact]
    public async Task Test_Reports_Models_When_The_Provider_Answers()
    {
        using var http = new HttpClient(new Stub(HttpStatusCode.OK, "{\"data\":[{\"id\":\"a\"},{\"id\":\"b\"}]}"));
        var r = await ProviderEditing.TestAsync(http, "https://api.example.com/v1", "sk-secret");
        Assert.True(r.Ok);
        Assert.Contains("2 models", r.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "rejected")]
    [InlineData(HttpStatusCode.InternalServerError, "error")]
    public async Task Test_Explains_A_Failure_Without_Echoing_The_Key(HttpStatusCode code, string word)
    {
        using var http = new HttpClient(new Stub(code, "{}"));
        var r = await ProviderEditing.TestAsync(http, "https://api.example.com/v1", "sk-secret-value");
        Assert.False(r.Ok);
        Assert.Contains(word, r.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-secret-value", r.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test_Needs_A_Usable_Address()
    {
        using var http = new HttpClient(new Stub(HttpStatusCode.OK, "{}"));
        Assert.False((await ProviderEditing.TestAsync(http, "", null)).Ok);
    }

    private sealed class Stub(HttpStatusCode code, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
    }

    private sealed class Profiles(params ProviderProfile[] all) : IProviderProfileStore
    {
        private readonly List<ProviderProfile> _rows = [.. all];
        public Task<ProviderProfile?> GetAsync(string profileId, CancellationToken ct = default) => Task.FromResult(_rows.FirstOrDefault(p => p.ProfileId == profileId));
        public Task<IReadOnlyList<ProviderProfile>> ListAsync(string userId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProviderProfile>>(_rows);
        public Task<IReadOnlyList<ProviderProfile>> ListByWorkspaceAsync(string workspaceId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProviderProfile>>([]);
        public Task CreateAsync(ProviderProfile profile, CancellationToken ct = default) { _rows.Add(profile); return Task.CompletedTask; }
        public Task<bool> UpdateAsync(ProviderProfile profile, CancellationToken ct = default)
        {
            var i = _rows.FindIndex(p => p.ProfileId == profile.ProfileId);
            if (i < 0) return Task.FromResult(false);
            _rows[i] = profile;
            return Task.FromResult(true);
        }
        public Task<bool> DeleteAsync(string profileId, CancellationToken ct = default) => Task.FromResult(_rows.RemoveAll(p => p.ProfileId == profileId) > 0);
    }

    private sealed class Credentials : Dictionary<string, string>, ICredentialStore
    {
        public Task StoreAsync(string key, string value, CancellationToken ct = default) { this[key] = value; return Task.CompletedTask; }
        public Task<string?> RetrieveAsync(string key, CancellationToken ct = default) => Task.FromResult(TryGetValue(key, out var v) ? v : null);
        public Task DeleteAsync(string key, CancellationToken ct = default) { Remove(key); return Task.CompletedTask; }
    }

    private sealed class Settings : IWorkspaceSettingsStore
    {
        private readonly Dictionary<(string Ws, string Key), string> _d = [];
        public Task<string?> GetGlobalAsync(string key, CancellationToken ct = default) => GetAsync("", key, ct);
        public Task<string?> GetAsync(string workspaceId, string key, CancellationToken ct = default) =>
            Task.FromResult(_d.TryGetValue((workspaceId, key), out var v) ? v : null);
        public Task SetAsync(string workspaceId, string key, string value, CancellationToken ct = default) { _d[(workspaceId, key)] = value; return Task.CompletedTask; }
        public Task DeleteAsync(string workspaceId, string key, CancellationToken ct = default) { _d.Remove((workspaceId, key)); return Task.CompletedTask; }
        public Task<IReadOnlyDictionary<string, string>> GetAllAsync(string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(_d.Where(k => k.Key.Ws == workspaceId).ToDictionary(k => k.Key.Key, k => k.Value, StringComparer.Ordinal));
    }
}
