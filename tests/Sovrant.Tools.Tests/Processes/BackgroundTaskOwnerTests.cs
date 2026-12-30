using Sovrant.Runtime.Auth;
using Sovrant.Tools.Tasks;

namespace Sovrant.Tools.Tests;

/// <summary>A server shares one task list: each person finds their own tasks.</summary>
public sealed class BackgroundTaskOwnerTests
{
    [Fact]
    public void A_task_is_found_by_whoever_started_it()
    {
        var registry = new BackgroundTaskRegistry();
        string id;
        using (AmbientPrincipal.Push("ann", "user"))
            id = registry.Add(new BackgroundTaskInfo()).Id;

        using (AmbientPrincipal.Push("bob", "user"))
        {
            Assert.False(registry.TryGet(id, out _));
            Assert.Empty(registry.All);
        }

        using (AmbientPrincipal.Push("ann", "user"))
            Assert.True(registry.TryGet(id, out _));

        Assert.Single(registry.All);
    }
}
