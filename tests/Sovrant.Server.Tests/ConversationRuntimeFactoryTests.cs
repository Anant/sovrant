using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Server.Tests;

/// <summary>A chat with a chosen agent gets everything an ordinary chat gets, only its instructions differ.</summary>
public sealed class ConversationRuntimeFactoryTests : IClassFixture<SovrantWebAppFactory>
{
    private readonly SovrantWebAppFactory _app;

    public ConversationRuntimeFactoryTests(SovrantWebAppFactory app) => _app = app;

    [Fact]
    public void A_Chat_With_An_Agent_Is_Wired_Like_An_Ordinary_One()
    {
        using var scope = _app.Services.CreateScope();
        var ordinary = ActivatorUtilities.CreateInstance<ConversationRuntime>(scope.ServiceProvider);

        var withAgent = ConversationRuntimeFactory.CreateChat(scope.ServiceProvider, "You are a reviewer.");

        Assert.Equal(Services(ordinary), Services(withAgent));
    }

    [Fact]
    public void An_Agent_Leaves_Out_Only_What_Is_For_Talking_To_A_Person()
    {
        using var scope = _app.Services.CreateScope();
        var ordinary = ActivatorUtilities.CreateInstance<ConversationRuntime>(scope.ServiceProvider);

        var agent = ConversationRuntimeFactory.CreateAgent(scope.ServiceProvider, "You are a reviewer.");

        Assert.Subset(
            new HashSet<string>(["_memoryInjector", "_intentGate", "_artifactStore", "_knowledgeRouter", "_attributionStore", "_engines"]),
            Services(ordinary).Except(Services(agent)).ToHashSet());
    }

    /// <summary>The names of the services a runtime holds.</summary>
    private static List<string> Services(ConversationRuntime runtime) =>
        typeof(ConversationRuntime).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Where(f => f.FieldType.Namespace?.StartsWith("Sovrant", StringComparison.Ordinal) == true && f.GetValue(runtime) is not null)
            .Select(f => f.Name).Order(StringComparer.Ordinal).ToList();
}
