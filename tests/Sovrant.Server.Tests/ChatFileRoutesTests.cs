using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Users;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 2 — adding, reading and sending files through the Server.</summary>
public sealed class ChatFileRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> SignedInAsync()
    {
        var user = await factory.Services.GetRequiredService<IUserService>().CreateAsync(ct: Ct);
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, "test", ct: Ct);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Plaintext);
        return client;
    }

    private static async Task<HttpResponseMessage> AddAsync(HttpClient client, string chat, string name, byte[] content)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(content), "file", name } };
        return await client.PostAsync(new Uri($"/v1/sessions/{chat}/files", UriKind.Relative), form, Ct);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task AFile_CanBeAdded_Listed_Downloaded_AndRemoved()
    {
        using var client = await SignedInAsync();
        var chat = $"files-{Guid.NewGuid():N}";

        using var added = await AddAsync(client, chat, "prices.csv", Encoding.UTF8.GetBytes("a,b\n1,2\n"));
        var id = (await JsonAsync(added)).GetProperty("id").GetString();
        using var listed = await client.GetAsync(new Uri($"/v1/sessions/{chat}/files", UriKind.Relative), Ct);
        using var downloaded = await client.GetAsync(new Uri($"/v1/sessions/{chat}/files/{id}", UriKind.Relative), Ct);
        using var removed = await client.DeleteAsync(new Uri($"/v1/sessions/{chat}/files/{id}", UriKind.Relative), Ct);

        Assert.Equal("prices.csv", (await JsonAsync(listed)).GetProperty("files")[0].GetProperty("name").GetString());
        Assert.Equal("a,b\n1,2\n", await downloaded.Content.ReadAsStringAsync(Ct));
        Assert.Equal("attachment", downloaded.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
    }

    [Fact]
    public async Task AnotherPersonsChat_DoesNotExist()
    {
        var chat = $"files-{Guid.NewGuid():N}";
        using var owner = await SignedInAsync();
        using var other = await SignedInAsync();
        using var added = await AddAsync(owner, chat, "a.txt", "x"u8.ToArray());
        var id = (await JsonAsync(added)).GetProperty("id").GetString();

        // Before the first message, each person sees only what they added.
        using var listed = await other.GetAsync(new Uri($"/v1/sessions/{chat}/files", UriKind.Relative), Ct);
        Assert.Empty((await JsonAsync(listed)).GetProperty("files").EnumerateArray());

        var me = await JsonAsync(await owner.GetAsync(new Uri("/v1/users/me", UriKind.Relative), Ct));
        factory.SessionStore.Seed(chat, ownerUserId: me.GetProperty("user_id").GetString(), new SessionEntry("m1", DateTimeOffset.UtcNow, "user", "hi"));

        foreach (var path in new[] { "files", $"files/{id}" })
        {
            using var read = await other.GetAsync(new Uri($"/v1/sessions/{chat}/{path}", UriKind.Relative), Ct);
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        }

        using var write = await AddAsync(other, chat, "b.txt", "x"u8.ToArray());
        using var delete = await other.DeleteAsync(new Uri($"/v1/sessions/{chat}/files/{id}", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Fact]
    public async Task AFileOverTheLimit_IsRefused()
    {
        using var small = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            var store = new LocalChatFileStore(Path.Combine(Path.GetTempPath(), "sovrant-" + Guid.NewGuid().ToString("N")), maxFileBytes: 16);
            services.AddSingleton(store);
            services.AddSingleton<IChatFiles>(store);
        }));
        using var client = small.CreateClient();
        // A second host has its own database, so its own person.
        var user = await small.Services.GetRequiredService<IUserService>().CreateAsync(ct: Ct);
        var token = await small.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, "test", ct: Ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Plaintext);

        using var response = await AddAsync(client, "files-limit", "big.bin", new byte[17]);

        Assert.False(response.IsSuccessStatusCode);
        Assert.Contains("larger than", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMessage_MustNameFilesItsChatHas()
    {
        using var client = await SignedInAsync();

        using var response = await client.PostAsJsonAsync(new Uri("/v1/chat/completions", UriKind.Relative),
            new { session_id = $"files-{Guid.NewGuid():N}", files = new[] { "nope" }, messages = new[] { new { role = "user", content = "hi" } } }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
