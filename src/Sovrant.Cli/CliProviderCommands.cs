using Microsoft.Extensions.DependencyInjection;
using Sovrant.Commands;
using Spectre.Console;

namespace Sovrant.Cli;

/// <summary>Whose settings this run of the command line reads; set once the runtime is loaded.</summary>
internal sealed class CliAccount
{
    public string UserId { get; set; } = Environment.UserName;
}

/// <summary>A chat command that works on the saved providers, asking in the terminal.</summary>
internal abstract class CliProvidersCommand(IServiceProvider services) : ISlashCommand
{
    public abstract string Name { get; }
    public IReadOnlyList<string> Aliases => [];
    public abstract string Description { get; }
    public string Category => "Config";

    public async Task<SlashCommandResult> ExecuteAsync(string args, CancellationToken ct = default)
    {
        using var http = new HttpClient();
        var providers = new CliProviders(services, new TerminalSetupPrompts(), http,
            services.GetRequiredService<CliAccount>().UserId, Environment.GetEnvironmentVariable);
        var canAsk = !Console.IsInputRedirected && AnsiConsole.Profile.Capabilities.Interactive;
        await RunAsync(providers, args.Trim(), canAsk, ct).ConfigureAwait(false);
        return new SlashCommandResult();
    }

    protected abstract Task RunAsync(CliProviders providers, string args, bool canAsk, CancellationToken ct);
}

internal sealed class CliModelCommand(IServiceProvider services) : CliProvidersCommand(services)
{
    public override string Name => "model";
    public override string Description => "Choose the model (/model), or name one (/model <name>).";

    protected override Task RunAsync(CliProviders providers, string args, bool canAsk, CancellationToken ct)
        => providers.ModelAsync(args, canAsk, ct);
}

internal sealed class CliProviderCommand(IServiceProvider services) : CliProvidersCommand(services)
{
    public override string Name => "provider";
    public override string Description => "Switch provider (/provider), or name one (/provider <name>).";

    protected override Task RunAsync(CliProviders providers, string args, bool canAsk, CancellationToken ct)
        => args.Length == 0 ? providers.PickProviderAsync(canAsk, ct) : providers.UseAsync(args, model: null, canAsk, ct);
}
