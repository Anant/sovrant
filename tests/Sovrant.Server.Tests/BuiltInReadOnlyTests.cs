using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;
using Sovrant.Tools.Help;
using Sovrant.Tools.Skills;

namespace Sovrant.Server.Tests;

/// <summary>Phase 169 — what Sovrant ships can be read and never changed.</summary>
public sealed class BuiltInReadOnlyTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    [Fact]
    public async Task Every_tab_lists_what_shipped_with_text_to_read()
    {
        var catalog = factory.Services.GetRequiredService<BuiltInCatalog>();
        foreach (var (section, _) in BuiltInCatalog.Sections)
        {
            var items = await catalog.ListAsync(section);
            Assert.NotEmpty(items);
            Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace(i.Text), i.Name));
            Assert.All(items, i => Assert.Equal(section != BuiltInSection.Tools, i.ChatSeed is not null));
        }
    }

    [Fact]
    public async Task A_team_skill_cannot_stand_in_for_a_shipped_one()
    {
        var registry = factory.Services.GetRequiredService<SkillRegistry>();
        var shipped = registry.All.First(s => s.Tier == "BuiltIn" && s.Trigger.Length > 0);

        var ex = Assert.Throws<InvalidOperationException>(() => registry.SaveGlobal("mine",
            $"---\nname: mine\ndescription: d\ntrigger: {shipped.Trigger}\n---\nbody"));

        Assert.Contains("built into Sovrant", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(await factory.Services.GetRequiredService<BuiltInCatalog>().ListAsync(BuiltInSection.Skills),
            i => i.Name == "Mine");
    }

    [Theory]
    [InlineData("guidelines/dotnet")]
    [InlineData("skills/architecture-decision")]
    public async Task Admins_are_refused_too(string path)
    {
        var users = factory.Services.GetRequiredService<IUserService>();
        var admin = await users.CreateAsync(userId: $"adm-{Guid.NewGuid():N}", role: "admin");
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(admin.UserId, name: "test");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/knowledge/{path}")
        {
            Content = new StringContent("---\nname: x\ndescription: y\n---\nchanged", Encoding.UTF8, "text/plain"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Plaintext);
        var response = await factory.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("built into Sovrant", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
