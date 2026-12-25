using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Tools;

namespace Sovrant.Runtime.Tests.Permissions;

public sealed class ViewToolCallTests
{
    private sealed class Policy(PolicyDecision decision) : IPermissionPolicy
    {
        public PolicyDecision Evaluate(string toolName, bool isDestructive) => decision;
    }

    private int _asked;
    private int _ran;

    private Task<ToolExecutionResult> Run(PolicyDecision policy, bool allow)
    {
        var executor = new DefaultToolExecutor(new InMemoryToolRegistry(), new Policy(policy), new NullGovernanceMonitor(),
            new DenyAllConfirmationHandler(), NullLogger<DefaultToolExecutor>.Instance);
        return executor.ExecuteForViewAsync(new ViewToolCall("github", "close_issue", JsonDocument.Parse("{}").RootElement,
            (_, _) => { _ran++; return Task.FromResult("Closed"); },
            _ => { _asked++; return Task.FromResult(allow); }));
    }

    [Fact]
    public async Task A_view_s_request_is_put_to_the_person_even_when_the_mode_would_not_ask()
    {
        var result = await Run(PolicyDecision.Allow, allow: true);

        Assert.False(result.IsError);
        Assert.Equal((1, 1), (_asked, _ran));
    }

    [Fact]
    public async Task Nothing_runs_when_the_person_says_no()
    {
        var result = await Run(PolicyDecision.Allow, allow: false);

        Assert.True(result.IsError);
        Assert.Equal((1, 0), (_asked, _ran));
    }

    [Fact]
    public async Task A_mode_that_refuses_changes_refuses_without_asking()
    {
        var result = await Run(PolicyDecision.Deny, allow: true);

        Assert.True(result.IsError);
        Assert.Equal((0, 0), (_asked, _ran));
    }
}
