using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Sovrant.Engine.Microsoft;
using Sovrant.Api.Auth;
using Sovrant.Api.Routing;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Logging;
using Sovrant.Cli;
using Sovrant.Commands;
using Sovrant.Runtime;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Mcp;

using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;
using Sovrant.Agents;
using Sovrant.Tools;
using Sovrant.Tools.Extended;
using Sovrant.Mcp;
using Microsoft.Extensions.Hosting;
using Spectre.Console;
using System.CommandLine;
using System.Text.Json;
using static Sovrant.Cli.TurnRunner;

// Phase 144: .env first, before anything reads an environment variable.
BootstrapConfigLoader.EnsureDotEnvLoaded();

// ── NO_COLOR honoring ─────────────────────────────────────────────────────────
// https://no-color.org/ — when NO_COLOR is set (any value), suppress ANSI color.
// --no-color flag is also handled below as a global option.
if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")) ||
    Array.Exists(args, a => a == "--no-color"))
{
    AnsiConsole.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
    AnsiConsole.Profile.Capabilities.Ansi = false;
}

// ── Global options ────────────────────────────────────────────────────────────
var modelOpt = new Option<string?>("--model")
    { Description = "Override the active LLM model.", Recursive = true };
var providerOpt = new Option<string?>("--provider")
    { Description = "Pin to a specific provider by name." };
var permModeOpt = new Option<string?>("--permission-mode")
    { Description = "Permission mode: default | acceptEdits | bypassPermissions | dontAsk | plan." };
var sessionOpt = new Option<string?>("--session")
    { Description = "Session ID to resume or create." };
var noStreamOpt = new Option<bool>("--no-stream")
    { Description = "Buffer the full response before printing." };
var ciOpt = new Option<bool>("--ci")
    { Description = "CI mode: machine-readable JSON output, CI permission policy, non-zero exit on error." };
var dbPathOpt = new Option<string?>("--db-path")
    { Description = "Override the SQLite database path (also settable via SOVRANT_DB_PATH env var)." };
var noColorOpt = new Option<bool>("--no-color")
    { Description = "Disable ANSI color output (also honored via the NO_COLOR env var)." };

// ── Root command ──────────────────────────────────────────────────────────────
var root = new RootCommand("Sovrant — multi-provider agentic AI assistant.");
root.Add(modelOpt);
root.Add(providerOpt);
root.Add(permModeOpt);
root.Add(sessionOpt);
root.Add(noStreamOpt);
root.Add(ciOpt);
root.Add(dbPathOpt);
root.Add(noColorOpt);

// ── 'status' subcommand ───────────────────────────────────────────────────────
var statusJsonOpt = new Option<bool>("--json")
    { Description = "Emit machine-readable JSON instead of a formatted table." };
var statusCmd = new Command("status", "Show provider health and routing statistics.");
statusCmd.Add(statusJsonOpt);
statusCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    if (ReportLocalOnly(sp, "'sovrant status'"))
        return;
    await InitAsync(sp, pr, ct).ConfigureAwait(false); // load the configured provider before pinging it
    if (sp.GetRequiredService<SovrantConfig>().InactiveProviderReason is { } inactive)
    {
        Fail(inactive); // no provider to ping
        return;
    }
    var router = sp.GetRequiredService<ISmartRouter>();
    await router.InitializeAsync(ct).ConfigureAwait(false);
    var statuses = router.GetStatus();
    if (pr.GetValue(statusJsonOpt))
        PrintStatusJson(statuses);
    else
        PrintStatus(statuses);
});
root.Add(statusCmd);

// ── 'auth' subcommand group ──────────────────────────────────────────────────
// Bucket-C of the config audit: keys live in the encrypted credential store
// instead of plaintext env vars / config files. Env vars still override at
// runtime for 12-factor / CI parity. Reads are deliberately prompt-based
// (no echo) so secrets don't appear in shell history or `ps`.
var authCmd = new Command("auth", "Manage encrypted credential store entries (LLM API keys, etc.).");

var authStdinOpt = new Option<bool>("--stdin")
    { Description = "Read the value from stdin (no terminal prompt). Useful for CI / piping." };
var authNameArg = new Argument<string>("name") { Description = "Logical name (e.g. llm, provider, brave, firecrawl, openrouter)." };

var authSetCmd = new Command("set", "Store a secret under <name> (no-echo prompt unless --stdin).");
authSetCmd.Add(authNameArg);
authSetCmd.Add(authStdinOpt);
authSetCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var name = pr.GetValue(authNameArg)!;
    var key = AuthCommandRegistry.ResolveKey(name);
    if (key is null)
    {
        AnsiConsole.MarkupLine($"[red]Unknown credential name '{Markup.Escape(name)}'.[/] Valid names: llm, provider, brave, firecrawl, openrouter.");
        Environment.ExitCode = 2;
        return;
    }

    string value;
    if (pr.GetValue(authStdinOpt))
    {
        value = (await Console.In.ReadToEndAsync(ct).ConfigureAwait(false)).Trim();
        if (string.IsNullOrEmpty(value))
        {
            AnsiConsole.MarkupLine("[red]No value received on stdin.[/]");
            Environment.ExitCode = 2;
            return;
        }
    }
    else
    {
        if (!CliFailures.CanAsk("Pipe the value in with --stdin."))
            return;
        value = AnsiConsole.Prompt(new TextPrompt<string>($"Enter value for [bold]{Markup.Escape(name)}[/]:")
            .PromptStyle("yellow")
            .Secret());
        if (string.IsNullOrWhiteSpace(value))
        {
            AnsiConsole.MarkupLine("[red]Empty value — nothing stored.[/]");
            Environment.ExitCode = 2;
            return;
        }
    }

    await using var sp = BuildServices(pr);
    // The credential store needs migrations applied before it can read/write.
    var storage = sp.GetRequiredService<Sovrant.Runtime.Storage.IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);

    var store = sp.GetRequiredService<Sovrant.Runtime.Mcp.ICredentialStore>();
    await store.StoreAsync(key, value, ct).ConfigureAwait(false);
    AnsiConsole.MarkupLine($"[green]Stored {Markup.Escape(name)} ({Markup.Escape(key)}).[/]");
});
authCmd.Add(authSetCmd);

var authListCmd = new Command("list", "List which credentials are configured (names only — never values).");
authListCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<Sovrant.Runtime.Storage.IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    var store = sp.GetRequiredService<Sovrant.Runtime.Mcp.ICredentialStore>();

    var rows = new List<(string Name, string Key, bool Stored)>();
    foreach (var (name, key) in AuthCommandRegistry.Names)
    {
        var stored = await store.RetrieveAsync(key, ct).ConfigureAwait(false) is { Length: > 0 };
        rows.Add((name, key, stored));
    }

    var table = new Table().AddColumns("Name", "Key", "Stored");
    foreach (var (name, key, stored) in rows)
    {
        table.AddRow(
            Markup.Escape(name),
            $"[grey]{Markup.Escape(key)}[/]",
            stored ? "[green]\u2713[/]" : "[grey]—[/]");
    }
    AnsiConsole.Write(table);
});
authCmd.Add(authListCmd);

var authDeleteCmd = new Command("delete", "Remove a credential from the store.");
authDeleteCmd.Add(authNameArg);
authDeleteCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var name = pr.GetValue(authNameArg)!;
    var key = AuthCommandRegistry.ResolveKey(name);
    if (key is null)
    {
        AnsiConsole.MarkupLine($"[red]Unknown credential name '{Markup.Escape(name)}'.[/]");
        Environment.ExitCode = 2;
        return;
    }

    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<Sovrant.Runtime.Storage.IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    var store = sp.GetRequiredService<Sovrant.Runtime.Mcp.ICredentialStore>();
    await store.DeleteAsync(key, ct).ConfigureAwait(false);
    AnsiConsole.MarkupLine($"[green]Deleted {Markup.Escape(name)}.[/]");
});
authCmd.Add(authDeleteCmd);
root.Add(authCmd);

// ── 'prompt' subcommand ───────────────────────────────────────────────────────
var messageArg = new Argument<string>("message") { Description = "The message to send to the assistant." };
var promptCmd = new Command("prompt", "Send a single message and exit.");
promptCmd.Add(messageArg);
promptCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var message = pr.GetValue(messageArg);
    var ciMode = pr.GetValue(ciOpt);

    if (!ciMode && !await CheckApiKeyAsync(ct).ConfigureAwait(false))
        return;

    await using var sp = BuildServices(pr);
    var sessionId = pr.GetValue(sessionOpt);

    async Task RunAsync(IConversationRuntime runtime)
    {
        var exitCode = ciMode
            ? await RunCiTurnAsync(runtime, message!, ct).ConfigureAwait(false)
            : await RunTurnAsync(runtime, message!, ct, pr.GetValue(noStreamOpt)).ConfigureAwait(false);
        // Not overwritten on success: a tool nobody could be asked about has already failed the command.
        if (exitCode != 0)
            Environment.ExitCode = exitCode;
    }

    if (sp.GetService<SovrantRemoteOptions>() is { } remote)
    {
        await RunConnectedAsync(sp, pr, remote, RunAsync, ct).ConfigureAwait(false);
        return;
    }

    await InitAsync(sp, pr, ct).ConfigureAwait(false);
    var local = sp.GetRequiredService<IConversationRuntime>();
    if (sessionId is not null)
        await local.InitializeSessionAsync(sessionId, ownerUserId: null, ct).ConfigureAwait(false);
    await RunAsync(local).ConfigureAwait(false);
});
root.Add(promptCmd);

// ── 'mcp-server' subcommand ───────────────────────────────────────────────────
var mcpTokenOpt = new Option<string?>("--token")
    { Description = "Bearer token required by SOVRANT_MCP_TOKEN. Must match the server-side env var." };

var mcpCmd = new Command("mcp-server", "Run as an MCP server on stdio for IDE integration (VS Code, Cursor, etc.).");
mcpCmd.Add(mcpTokenOpt);
mcpCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    // ── Token validation ──────────────────────────────────────────────────
    // If SOVRANT_MCP_TOKEN is set, the caller must provide a matching --token.
    // stderr is used for diagnostics so it doesn't corrupt the stdout JSON-RPC transport.
    var tokenError = McpTokenValidator.Validate(pr.GetValue(mcpTokenOpt));
    if (tokenError is not null)
    {
        await Console.Error.WriteLineAsync($"sovrant mcp-server: {tokenError}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        Environment.ExitCode = 1;
        return;
    }

    var config = ConfigLoader.Load();
    var bootstrap = BootstrapConfigLoader.Load(args);
    var model = pr.GetValue(modelOpt);

    // Force dontAsk permission mode — MCP server is non-interactive.
    config = new SovrantConfig
    {
        Model = model ?? config.Model,
        MaxTokens = config.MaxTokens,
        PermissionMode = PermissionMode.DontAsk,
        BaseUrl = config.BaseUrl,
        ApiKey = config.ApiKey,
        CompactThreshold = config.CompactThreshold,
    };

    var host = Host.CreateDefaultBuilder()
        .ConfigureServices(services =>
        {
            // Suppress console logging — stdout is the JSON-RPC transport.
            services.AddLogging(b => b.AddSovrantLogging(
                consoleMinOverride: LogLevel.None,
                logFileOverride: bootstrap.LogFile));
            services.AddSovrantRuntime(config, bootstrap);
            services.AddSovrantTools();
            services.AddSingleton<Sovrant.Runtime.Folders.CommandLineWorkingDirectory>();
            services.AddOrchestrationSystem(); // the team, swarm and agent tools need it
            services.AddMicrosoftAgentEngine();
            services.AddSingleton<IPermissionPolicy>(new CiPermissionPolicy());
            // Nobody can be asked, so changes stay in the folder the IDE started the server in.
            services.AddSingleton(new Sovrant.Runtime.Folders.CommandLineWriteLimit(Directory.GetCurrentDirectory()));
            services.AddSingleton<IUserInputProvider, CiUserInputProvider>();
            services.AddSovrantMcpServer();
        })
        .Build();

    // Seed tools and initialize runtime (MCP clients, router) before accepting connections.
    // Some tools read the database as they are built, so it has to exist first (as in the Server).
    await host.Services.GetRequiredService<IStorageProvider>().InitializeAsync(ct).ConfigureAwait(false);
    host.Services.GetRequiredService<ToolRegistrar>().RegisterAll();
    await CliProviderSettings.InitializeAsync(host.Services, ServerSignOut.SessionTokenKey, ct).ConfigureAwait(false);

    // Pin to a specific provider if requested.
    var providerName = pr.GetValue(providerOpt);
    if (providerName is not null)
    {
        var router = host.Services.GetRequiredService<ISmartRouter>();
        await router.PinProviderAsync(providerName, ct).ConfigureAwait(false);
    }

    // Block on stdio until the IDE closes the pipe.
    await host.RunAsync(ct).ConfigureAwait(false);
});
root.Add(mcpCmd);

// ── 'swarm' subcommand ───────────────────────────────────────────────────────
// The positional `task` argument is *optional* because it can also come from a
// file via --file/-f. Long master prompts (multi-paragraph design briefs) are
// painful to paste on a terminal, especially with embedded quotes/backticks
// that the shell mangles, so reading from disk is the more accurate path.
var swarmTaskArg = new Argument<string?>("task")
    { Description = "The task to decompose and execute via swarm. Optional when --file is set.", Arity = ArgumentArity.ZeroOrOne };
var swarmFileOpt = new Option<string?>("--file", "-f")
    { Description = "Path to a .md or .txt file whose contents are the master prompt. Mutually exclusive with the positional task argument." };
var swarmBudgetOpt = new Option<int?>("--budget") { Description = "Override the token budget." };
var swarmMaxAgentsOpt = new Option<int?>("--max-agents") { Description = "Override max concurrent agents." };
var swarmDryRunOpt = new Option<bool>("--dry-run") { Description = "Show decomposed plan without executing." };

var swarmCmd = new Command("swarm", "Decompose and execute a task via parallel agent swarm.");
swarmCmd.Add(swarmTaskArg);
swarmCmd.Add(swarmFileOpt);
swarmCmd.Add(swarmBudgetOpt);
swarmCmd.Add(swarmMaxAgentsOpt);
swarmCmd.Add(swarmDryRunOpt);
swarmCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    if (ReportLocalOnly(sp, "'sovrant swarm'"))
        return;
    await InitAsync(sp, pr, ct).ConfigureAwait(false);

    // Read now: the registered SwarmConfig was built with the tools, before a .sovrant/swarm.json is imported.
    var swarmConfig = await sp.GetRequiredService<Sovrant.Agents.Swarm.ISwarmConfigStore>().GetAsync(ct: ct).ConfigureAwait(false);
    if (!swarmConfig.Enabled)
    {
        AnsiConsole.MarkupLine(
            "[red]Swarm orchestration is turned off.[/] Turn on [bold]Swarm Enabled[/] under Orchestration in the Desktop app, "
            + "or add .sovrant/swarm.json with {\"enabled\": true} in this folder.");
        Environment.ExitCode = 1;
        return;
    }

    // Resolve the task: --file wins, then positional, then error.
    var positionalTask = pr.GetValue(swarmTaskArg);
    var filePath = pr.GetValue(swarmFileOpt);
    string task;
    if (!string.IsNullOrWhiteSpace(filePath))
    {
        if (!string.IsNullOrWhiteSpace(positionalTask))
        {
            AnsiConsole.MarkupLine("[red]Error:[/] pass either a task argument or --file, not both.");
            Environment.ExitCode = 1;
            return;
        }
        try
        {
            task = await Sovrant.Agents.Swarm.SwarmPromptFile.LoadAsync(filePath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            Environment.ExitCode = 1;
            return;
        }
        AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
            $"[grey dim]Loaded {task.Length} chars from {Markup.Escape(Sovrant.Agents.Swarm.SwarmPromptFile.ResolvePath(filePath))}[/]");
    }
    else if (!string.IsNullOrWhiteSpace(positionalTask))
    {
        task = positionalTask;
    }
    else
    {
        AnsiConsole.MarkupLine("[red]Error:[/] provide a task argument or --file <path>.");
        Environment.ExitCode = 1;
        return;
    }

    var dryRun = pr.GetValue(swarmDryRunOpt);

    var decomposer = sp.GetRequiredService<Sovrant.Agents.Swarm.ISwarmDecomposer>();
    var orchestrator = sp.GetRequiredService<Sovrant.Agents.Swarm.ISwarmOrchestrator>();
    var qualityGate = sp.GetRequiredService<Sovrant.Agents.Swarm.SwarmQualityGate>();
    var stateTracker = sp.GetRequiredService<Sovrant.Agents.Swarm.ISwarmStateTracker>();

    AnsiConsole.MarkupLine("[bold]Decomposing task...[/]");
    Sovrant.Agents.Swarm.SwarmPlan plan;
    try
    {
        plan = await decomposer.DecomposeAsync(task, swarmConfig, ct).ConfigureAwait(false);
    }
    catch (InvalidOperationException ex)
    {
        Fail($"Couldn't plan the task: {ex.Message}");
        return;
    }

    AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
        $"[green]Plan:[/] {plan.Tasks.Count} tasks across {plan.WaveCount} waves");

    if (dryRun)
    {
        for (var w = 0; w < plan.WaveCount; w++)
        {
            AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture, $"\n[bold]Wave {w}[/]");
            foreach (var t in plan.GetWave(w))
                AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
                    $"  [cyan]{Markup.Escape(t.Id)}[/]: {Markup.Escape(t.Description)}");
        }
        return;
    }

    AnsiConsole.MarkupLine("[bold]Executing swarm...[/]");
    Sovrant.Agents.Swarm.SwarmResult result;
    try
    {
        result = await orchestrator.ExecuteAsync(plan, swarmConfig, onEvent: evt =>
        {
            switch (evt)
            {
                case Sovrant.Agents.Swarm.SwarmEvent.TaskStarted ts:
                    AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
                        $"  [blue]\u25b6[/] {Markup.Escape(ts.TaskId)} \u2192 {Markup.Escape(ts.AgentName)}");
                    break;
                case Sovrant.Agents.Swarm.SwarmEvent.TaskCompleted tc:
                    AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
                        $"  [green]\u2713[/] {Markup.Escape(tc.TaskId)} ({tc.TokensUsed} tokens)");
                    break;
                case Sovrant.Agents.Swarm.SwarmEvent.TaskFailed tf:
                    AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
                        $"  [red]\u2717[/] {Markup.Escape(tf.TaskId)}: {Markup.Escape(tf.Error)}");
                    break;
            }
        }, ct: ct).ConfigureAwait(false);
    }
    catch (TimeoutException ex)
    {
        Fail(ex.Message);
        return;
    }

    var verdict = swarmConfig.QualityGateEnabled && result.Status == Sovrant.Agents.Swarm.SwarmStatus.Completed
        ? await qualityGate.ReviewAsync(result.SwarmId, task, result.CombinedOutput, ct).ConfigureAwait(false)
        : null;
    Console.Write(SwarmReport.Format(result, verdict));
    if (SwarmReport.ExitCode(result) is var swarmExit and not 0)
        Environment.ExitCode = swarmExit;
});
root.Add(swarmCmd);

// ── 'db import-swarm' subcommand ──────────────────────────────────────────────
// One-shot migration helper: imports legacy ~/.sovrant/swarm/sessions/*.jsonl
// files into the swarm_events table (Phase 37.5). Safe to re-run; existing rows
// for the same swarmId are not deduped at the row level — operators are expected
// to use --delete-source after a clean run.
var importDirOpt = new Option<string?>("--dir")
    { Description = "Sessions directory to import. Defaults to ~/.sovrant/swarm/sessions." };
var importDeleteSourceOpt = new Option<bool>("--delete-source")
    { Description = "Delete each JSONL file after it has been imported successfully." };

var dbCmd = new Command("db", "Database maintenance and migration helpers.");
var importSwarmCmd = new Command("import-swarm", "Import legacy JSONL swarm sessions into the swarm_events table.");
importSwarmCmd.Add(importDirOpt);
importSwarmCmd.Add(importDeleteSourceOpt);
importSwarmCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var dir = pr.GetValue(importDirOpt) ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".sovrant", "swarm", "sessions");
    var deleteSource = pr.GetValue(importDeleteSourceOpt);

    if (!Directory.Exists(dir))
    {
        AnsiConsole.MarkupLine($"[yellow]No sessions directory at[/] {Markup.Escape(dir)} — nothing to import.");
        return;
    }

    var files = Directory.GetFiles(dir, "*.jsonl");
    if (files.Length == 0)
    {
        AnsiConsole.MarkupLine($"[yellow]No .jsonl files in[/] {Markup.Escape(dir)} — nothing to import.");
        return;
    }

    await using var sp = BuildServices(pr);
    var store = sp.GetRequiredService<ISwarmEventStore>();

    var totalEvents = 0;
    var skipped = 0;
    var importedFiles = 0;

    foreach (var file in files)
    {
        var swarmId = Path.GetFileNameWithoutExtension(file);
        var eventsInFile = 0;

        try
        {
            using var reader = new StreamReader(file);
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var record = JsonlSwarmImport.TryBuildRecord(swarmId, line);
                if (record is null)
                {
                    skipped++;
                    continue;
                }

                await store.RecordEventAsync(record, ct).ConfigureAwait(false);
                eventsInFile++;
            }

            totalEvents += eventsInFile;
            importedFiles++;
            AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
                $"  [green]\u2713[/] {Markup.Escape(Path.GetFileName(file))} \u2192 {eventsInFile} events");

            if (deleteSource)
                File.Delete(file);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
                $"  [red]\u2717[/] {Markup.Escape(Path.GetFileName(file))}: {Markup.Escape(ex.Message)}");
        }
    }

    AnsiConsole.MarkupLine(System.Globalization.CultureInfo.InvariantCulture,
        $"\n[bold]Imported[/] {totalEvents} events from {importedFiles} file(s){(skipped > 0 ? $", skipped {skipped} unparseable line(s)" : "")}.");
    if (deleteSource && importedFiles > 0)
        AnsiConsole.MarkupLine("[grey dim]Source files deleted (--delete-source).[/]");
});
dbCmd.Add(importSwarmCmd);

// ── 'db status' — path, schema version, table row counts ─────────────────────
var dbStatusCmd = new Command("status", "Show DB path, schema version, and row counts per table.");
dbStatusCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    var health = storage.CheckHealth();

    AnsiConsole.MarkupLine($"[bold]DB path:[/]        {Markup.Escape(storage.DatabasePath ?? "(unknown)")}");
    AnsiConsole.MarkupLine($"[bold]Schema version:[/] {storage.SchemaVersion}");
    AnsiConsole.MarkupLine($"[bold]Health:[/]         {(health.Ok ? "[green]ok[/]" : $"[red]error[/] — {Markup.Escape(health.Error ?? "unknown")}")}");

    if (!health.Ok || storage is not ISqliteConnectionFactory factory)
        return;

    await using var conn = factory.CreateReadOnlyConnection();
    var tables = new List<string>();
    await using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            tables.Add(r.GetString(0));
    }

    var table = new Table().AddColumns("Table", "Rows");
    foreach (var t in tables)
    {
        await using var cmd = conn.CreateCommand();
#pragma warning disable CA2100 // table names come from sqlite_master, not user input
        cmd.CommandText = $"SELECT COUNT(*) FROM \"{t}\"";
#pragma warning restore CA2100
        var count = Convert.ToInt64(
            await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
        table.AddRow(t, count.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    AnsiConsole.Write(table);
});
dbCmd.Add(dbStatusCmd);

// ── 'db version' — just the integer schema version ──────────────────────────
var dbVersionCmd = new Command("version", "Print the current schema version integer.");
dbVersionCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    Console.WriteLine(storage.SchemaVersion);
});
dbCmd.Add(dbVersionCmd);

// ── 'db migrate --dry-run' — list pending migrations without applying ───────
var dryRunOpt = new Option<bool>("--dry-run")
    { Description = "List pending migrations without applying them." };
var dbMigrateCmd = new Command("migrate", "Apply pending migrations, or list them with --dry-run.");
dbMigrateCmd.Add(dryRunOpt);
dbMigrateCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var dryRun = pr.GetValue(dryRunOpt);
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();

    if (!dryRun)
    {
        await storage.InitializeAsync(ct).ConfigureAwait(false);
        AnsiConsole.MarkupLine($"[green]\u2713[/] Migrated to schema version {storage.SchemaVersion}.");
        return;
    }

    // Dry-run: open a read-only connection, ask MigrationRunner for pending.
    if (storage is not ISqliteConnectionFactory factory)
    {
        AnsiConsole.MarkupLine("[red]Current storage provider does not support dry-run.[/]");
        Environment.ExitCode = 1;
        return;
    }

    using var conn = factory.CreateConnection();
    var pending = MigrationRunner.GetPendingMigrations(conn);

    if (pending.Count == 0)
    {
        AnsiConsole.MarkupLine("[grey]No pending migrations — DB is up to date.[/]");
        return;
    }

    AnsiConsole.MarkupLine($"[bold]{pending.Count} pending migration(s):[/]");
    foreach (var (v, d) in pending)
        AnsiConsole.MarkupLine($"  V{v:D3} — {Markup.Escape(d)}");
});
dbCmd.Add(dbMigrateCmd);

// ── 'db backup' — checkpoint WAL and copy the DB file ───────────────────────
var backupPathArg = new Argument<string?>("path")
{
    Description = "Destination path. Defaults to {db}.bak-{schema_version}.",
    Arity = ArgumentArity.ZeroOrOne,
};
var dbBackupCmd = new Command("backup", "Checkpoint the WAL and copy the DB file to a backup path.");
dbBackupCmd.Add(backupPathArg);
dbBackupCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);

    var dbPath = storage.DatabasePath;
    if (string.IsNullOrEmpty(dbPath) || !File.Exists(dbPath))
    {
        AnsiConsole.MarkupLine("[red]No DB file to back up.[/]");
        Environment.ExitCode = 1;
        return;
    }

    var dest = pr.GetValue(backupPathArg)
        ?? $"{dbPath}.bak-{storage.SchemaVersion}";

    if (storage is ISqliteConnectionFactory factory)
    {
        await using var conn = factory.CreateConnection();
        await using var cmd = conn.CreateCommand();
        // Fold the WAL into the main file so a plain File.Copy captures
        // a consistent snapshot. TRUNCATE mode flushes then resets the WAL.
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    File.Copy(dbPath, dest, overwrite: true);
    AnsiConsole.MarkupLine($"[green]\u2713[/] Backed up to {Markup.Escape(dest)}");
});
dbCmd.Add(dbBackupCmd);

// ── 'db inspect <table>' — print schema + first N rows ──────────────────────
var inspectTableArg = new Argument<string>("table") { Description = "Name of the table to inspect." };
var inspectLimitOpt = new Option<int>("--limit")
    { Description = "Number of rows to print (default 20).", DefaultValueFactory = _ => 20 };
var dbInspectCmd = new Command("inspect", "Print a table's schema and first N rows.");
dbInspectCmd.Add(inspectTableArg);
dbInspectCmd.Add(inspectLimitOpt);
dbInspectCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var tableName = pr.GetValue(inspectTableArg)!;
    var limit = pr.GetValue(inspectLimitOpt);

    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);

    if (storage is not ISqliteConnectionFactory factory)
    {
        AnsiConsole.MarkupLine("[red]Current storage provider does not support inspect.[/]");
        Environment.ExitCode = 1;
        return;
    }

    // Validate the table name against sqlite_master to avoid injection via
    // the command-line argument, then interpolate the validated name.
    await using var conn = factory.CreateReadOnlyConnection();
    await using (var check = conn.CreateCommand())
    {
        check.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name=$n";
        check.Parameters.AddWithValue("$n", tableName);
        if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
        {
            AnsiConsole.MarkupLine($"[red]No such table:[/] {Markup.Escape(tableName)}");
            Environment.ExitCode = 1;
            return;
        }
    }

    // Schema.
    AnsiConsole.MarkupLine($"[bold]Schema for[/] {Markup.Escape(tableName)}");
    await using (var cmd = conn.CreateCommand())
    {
#pragma warning disable CA2100 // name validated above against sqlite_master
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\")";
#pragma warning restore CA2100
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var st = new Table().AddColumns("cid", "name", "type", "notnull", "dflt_value", "pk");
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            st.AddRow(
                r.GetValue(0)?.ToString() ?? "",
                r.GetValue(1)?.ToString() ?? "",
                r.GetValue(2)?.ToString() ?? "",
                r.GetValue(3)?.ToString() ?? "",
                r.GetValue(4)?.ToString() ?? "",
                r.GetValue(5)?.ToString() ?? "");
        }
        AnsiConsole.Write(st);
    }

    // Rows.
    AnsiConsole.MarkupLine($"[bold]First {limit} row(s)[/]");
    await using (var cmd = conn.CreateCommand())
    {
#pragma warning disable CA2100 // table name validated; limit bound as parameter
        cmd.CommandText = $"SELECT * FROM \"{tableName}\" LIMIT $lim";
#pragma warning restore CA2100
        cmd.Parameters.AddWithValue("$lim", limit);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var cols = new string[r.FieldCount];
        for (int i = 0; i < r.FieldCount; i++) cols[i] = r.GetName(i);
        var rt = new Table().AddColumns(cols);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = new string[r.FieldCount];
            for (int i = 0; i < r.FieldCount; i++)
            {
                var v = await r.IsDBNullAsync(i, ct).ConfigureAwait(false)
                    ? "null"
                    : r.GetValue(i)?.ToString() ?? "";
                if (v.Length > 80) v = v[..77] + "...";
                row[i] = Markup.Escape(v);
            }
            rt.AddRow(row);
        }
        AnsiConsole.Write(rt);
    }
});
dbCmd.Add(dbInspectCmd);

// ── 'db init' — explicit first-boot initialisation ────────────────────────────
var dbInitCmd = new Command("init", "Initialise the database (run migrations and seed default data). Safe to re-run.");
dbInitCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    AnsiConsole.MarkupLine($"[green]\u2713[/] Database initialised at schema version {storage.SchemaVersion}.");
    AnsiConsole.MarkupLine($"   Path: {Markup.Escape(storage.DatabasePath ?? "(unknown)")}");
});
dbCmd.Add(dbInitCmd);

// ── 'db reset' — drop and re-create from scratch ──────────────────────────────
var resetConfirmOpt = new Option<bool>("--yes")
    { Description = "Skip the confirmation prompt (for scripting)." };
var dbResetCmd = new Command("reset", "Delete the database and re-initialise from scratch. All data will be lost.");
dbResetCmd.Add(resetConfirmOpt);
dbResetCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();

    var dbPath = storage.DatabasePath;
    if (string.IsNullOrEmpty(dbPath))
    {
        AnsiConsole.MarkupLine("[red]Cannot determine database path.[/]");
        Environment.ExitCode = 1;
        return;
    }

    if (!pr.GetValue(resetConfirmOpt))
    {
        AnsiConsole.MarkupLine($"[yellow bold]WARNING:[/] This will permanently delete [bold]{Markup.Escape(dbPath)}[/] and all data in it.");
        if (!CliFailures.CanAsk("Add --yes to reset without asking."))
            return;
        if (!await AnsiConsole.ConfirmAsync("Are you sure you want to reset the database?", defaultValue: false, ct).ConfigureAwait(false))
        {
            AnsiConsole.MarkupLine("[grey]Cancelled.[/]");
            return;
        }
    }

    // Delete DB + WAL/SHM sidecars.
    string[] dbSuffixes = ["", "-wal", "-shm"];
    foreach (var suffix in dbSuffixes)
    {
        var path = dbPath + suffix;
        if (File.Exists(path))
            File.Delete(path);
    }

    // Re-initialise from scratch.
    var freshStorage = new SqliteStorageProvider(
        sp.GetRequiredService<ILogger<SqliteStorageProvider>>(), dbPath);
    await freshStorage.InitializeAsync(ct).ConfigureAwait(false);

    AnsiConsole.MarkupLine($"[green]\u2713[/] Database reset to schema version {freshStorage.SchemaVersion}.");
    AnsiConsole.MarkupLine($"   Path: {Markup.Escape(dbPath)}");
});
dbCmd.Add(dbResetCmd);

root.Add(dbCmd);

// ── 'uninstall' — wipe Sovrant state for fresh-install testing ───────────────
var uninstallYesOpt = new Option<bool>("--yes")
    { Description = "Skip the confirmation prompt (for scripting)." };
var uninstallIncludeProjectOpt = new Option<bool>("--include-project")
    { Description = "Also delete the project-level .sovrant/ directory in the current working directory." };
var uninstallCmd = new Command("uninstall",
    "Delete all on-disk Sovrant state (~/.sovrant/) so the next launch starts from scratch. Use --include-project to also remove the project-level .sovrant/ directory.");
uninstallCmd.Add(uninstallYesOpt);
uninstallCmd.Add(uninstallIncludeProjectOpt);
uninstallCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var userDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".sovrant");
    var projectDir = Path.Combine(Directory.GetCurrentDirectory(), ".sovrant");
    var includeProject = pr.GetValue(uninstallIncludeProjectOpt);

    var targets = new List<string>();
    if (Directory.Exists(userDir)) targets.Add(userDir);
    if (includeProject && Directory.Exists(projectDir) &&
        !string.Equals(Path.GetFullPath(projectDir), Path.GetFullPath(userDir), StringComparison.OrdinalIgnoreCase))
    {
        targets.Add(projectDir);
    }

    if (targets.Count == 0)
    {
        AnsiConsole.MarkupLine("[grey]Nothing to remove. No Sovrant state directories found.[/]");
        return;
    }

    AnsiConsole.MarkupLine("[yellow bold]This will permanently delete:[/]");
    foreach (var t in targets)
        AnsiConsole.MarkupLine($"  • {Markup.Escape(t)}");
    AnsiConsole.WriteLine();
    AnsiConsole.MarkupLine("[grey]Includes the SQLite database (sessions, memory, audit), keystore, logs, and any saved profiles.[/]");
    AnsiConsole.WriteLine();

    if (!pr.GetValue(uninstallYesOpt))
    {
        if (!CliFailures.CanAsk("Add --yes to uninstall without asking."))
            return;
        if (!await AnsiConsole.ConfirmAsync("Proceed?", defaultValue: false, ct).ConfigureAwait(false))
        {
            AnsiConsole.MarkupLine("[grey]Cancelled.[/]");
            return;
        }
    }

    var removed = 0;
    foreach (var t in targets)
    {
        try
        {
            Directory.Delete(t, recursive: true);
            AnsiConsole.MarkupLine($"[green]\u2713[/] Removed {Markup.Escape(t)}");
            removed++;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]\u2717[/] Failed to remove {Markup.Escape(t)}: {Markup.Escape(ex.Message)}");
            AnsiConsole.MarkupLine("[grey]  Tip: close any running Sovrant processes (Desktop, Web, Server) and try again.[/]");
            Environment.ExitCode = 1;
        }
    }

    if (removed > 0)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[green bold]Uninstall complete.[/] The next launch will run the first-run setup wizard.");
    }
});
root.Add(uninstallCmd);

// ── 'document' subcommand group ──────────────────────────────────────────────
root.Add(DocumentCommand.Build(BuildServices, sp => ReportLocalOnly(sp, "'sovrant document'")));

// ── 'connect' subcommand ─────────────────────────────────────────────────────
var connectUrlArg = new Argument<string>("url") { Description = "Base URL of the Sovrant server (e.g. https://my-server:5443 or http://localhost:5200)." };
var connectTokenOpt = new Option<string?>("--token") { Description = "Bearer token for the server. If omitted, run 'sovrant login' after connecting." };
var connectCmd = new Command("connect", "Switch to remote mode and connect to a shared Sovrant server.");
connectCmd.Add(connectUrlArg);
connectCmd.Add(connectTokenOpt);
connectCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var url = pr.GetValue(connectUrlArg)!;
    var token = pr.GetValue(connectTokenOpt);
    var bootstrap = BootstrapConfigLoader.Load(args);

    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
    {
        if (await ServerAddress.CheckAsync(url, http, ct).ConfigureAwait(false) is { } problem)
        {
            Fail(problem);
            return;
        }
    }

    var minServices = new ServiceCollection();
    minServices.AddSovrantStorage(bootstrap);
    await using var minSp = minServices.BuildServiceProvider();
    var storage = minSp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    var store = minSp.GetRequiredService<ICredentialStore>();

    // A saved token is only for the server it came from.
    var previousUrl = await store.RetrieveAsync(CredentialKeys.RemoteServerUrl, ct).ConfigureAwait(false);
    if (token is null && !string.Equals(previousUrl?.TrimEnd('/'), url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
        await store.DeleteAsync(CredentialKeys.RemoteApiToken, ct).ConfigureAwait(false);

    await store.StoreAsync(CredentialKeys.RuntimeMode, "remote", ct).ConfigureAwait(false);
    await store.StoreAsync(CredentialKeys.RemoteServerUrl, url, ct).ConfigureAwait(false);
    if (token is not null)
        await store.StoreAsync(CredentialKeys.RemoteApiToken, token, ct).ConfigureAwait(false);

    AnsiConsole.MarkupLine($"[green]Connected to [bold]{Markup.Escape(url)}[/].[/]");
    AnsiConsole.MarkupLine("[grey]Run [bold]sovrant login[/] to authenticate with the server.[/]");
});
root.Add(connectCmd);

// ── 'disconnect' subcommand ───────────────────────────────────────────────────
var disconnectCmd = new Command("disconnect", "Switch back to local (embedded) mode.");
disconnectCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var bootstrap = BootstrapConfigLoader.Load(args);
    var minServices = new ServiceCollection();
    minServices.AddSovrantStorage(bootstrap);
    await using var minSp = minServices.BuildServiceProvider();
    var storage = minSp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    var store = minSp.GetRequiredService<ICredentialStore>();

    await store.StoreAsync(CredentialKeys.RuntimeMode, "local", ct).ConfigureAwait(false);
    await store.DeleteAsync(CredentialKeys.RemoteServerUrl, ct).ConfigureAwait(false);
    await store.DeleteAsync(CredentialKeys.RemoteApiToken, ct).ConfigureAwait(false);

    AnsiConsole.MarkupLine("[green]Disconnected. Switched to local (embedded) mode.[/]");
});
root.Add(disconnectCmd);

// ── 'login' subcommand ────────────────────────────────────────────────────────
const string CliTokenKey = ServerSignOut.SessionTokenKey;
var loginEmailOpt = new Option<string?>("--email") { Description = "Account email address." };
var loginPasswordOpt = new Option<string?>("--password") { Description = "Account password." };
var loginCmd = new Command("login", "Authenticate with a Sovrant server and store a session token.");
loginCmd.Add(loginEmailOpt);
loginCmd.Add(loginPasswordOpt);
loginCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    if ((pr.GetValue(loginEmailOpt) is null || pr.GetValue(loginPasswordOpt) is null)
        && !CliFailures.CanAsk("Pass --email and --password."))
    {
        return;
    }

    var email = pr.GetValue(loginEmailOpt)
        ?? AnsiConsole.Prompt(new TextPrompt<string>("Email:").PromptStyle("cyan"));
    var password = pr.GetValue(loginPasswordOpt)
        ?? AnsiConsole.Prompt(new TextPrompt<string>("Password:").PromptStyle("cyan").Secret());

    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);
    var store = sp.GetRequiredService<ICredentialStore>();

    // Remote mode: authenticate against the server via HTTP.
    var remoteOpts = sp.GetService<SovrantRemoteOptions>();
    if (remoteOpts is not null)
    {
        using var http = new HttpClient { BaseAddress = new Uri(remoteOpts.Url!.TrimEnd('/')) };
        var body = JsonSerializer.Serialize(new { email, password });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try
        {
            resp = await http.PostAsync(new Uri("/v1/auth/login", UriKind.Relative), content, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            Fail(ConnectedMode.Explain(ex, remoteOpts.Url!)!);
            return;
        }
        if (!resp.IsSuccessStatusCode)
        {
            AnsiConsole.MarkupLine($"[red]Login failed ({(int)resp.StatusCode}). Check your credentials.[/]");
            Environment.ExitCode = 1;
            return;
        }
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonDocument.Parse(json);
        var token = doc.RootElement.TryGetProperty("token", out var t) ? t.GetString() : null;
        var userId = doc.RootElement.TryGetProperty("user_id", out var u) ? u.GetString() : email;
        if (string.IsNullOrEmpty(token))
        {
            AnsiConsole.MarkupLine("[red]Login failed: server returned no token.[/]");
            Environment.ExitCode = 1;
            return;
        }
        await store.StoreAsync(CredentialKeys.RemoteApiToken, token, ct).ConfigureAwait(false);
        await store.StoreAsync(CliTokenKey, token, ct).ConfigureAwait(false);
        // Hot-swap the token in the options so subsequent commands in this process use the new token.
        remoteOpts.ApiToken = token;
        AnsiConsole.MarkupLine($"[green]Logged in as {Markup.Escape(userId ?? email)}.[/]");
        return;
    }

    // Local mode: authenticate via embedded IIdentityService.
    var identity = sp.GetRequiredService<Sovrant.Runtime.Auth.IIdentityService>();
    var result = await identity.LoginAsync(email, password, ct: ct).ConfigureAwait(false);
    if (!result.Success || result.Token is null)
    {
        AnsiConsole.MarkupLine($"[red]Login failed: {Markup.Escape(result.Error ?? "unknown error")}[/]");
        Environment.ExitCode = 1;
        return;
    }

    await store.StoreAsync(CliTokenKey, result.Token, ct).ConfigureAwait(false);
    AnsiConsole.MarkupLine($"[green]Logged in as {Markup.Escape(result.UserId ?? email)} ({Markup.Escape(result.Role ?? "user")}).[/]");
});
root.Add(loginCmd);

// ── 'logout' subcommand ───────────────────────────────────────────────────────
var logoutCmd = new Command("logout", "Revoke the stored session token.");
logoutCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);

    var store = sp.GetRequiredService<ICredentialStore>();

    // Remote mode: end the session on the server and forget both stored tokens.
    var remoteOpts = sp.GetService<SovrantRemoteOptions>();
    if (remoteOpts is not null)
    {
        using var server = new HttpClient { BaseAddress = new Uri(remoteOpts.Url!.TrimEnd('/')) };
        var message = await ServerSignOut.RunAsync(store, server, ct).ConfigureAwait(false) switch
        {
            SignOutResult.SignedOut => "[green]Logged out.[/]",
            SignOutResult.ForgottenOnly => "[yellow]Logged out here, but the server did not confirm it. The session stays valid there until it expires.[/]",
            SignOutResult.TokenRemoved => "[green]Removed the token from this computer.[/] It still works on the server until it is revoked there.",
            _ => "[yellow]No stored session token — already logged out.[/]",
        };
        AnsiConsole.MarkupLine(message);
        return;
    }

    var plaintext = await store.RetrieveAsync(CliTokenKey, ct).ConfigureAwait(false);
    if (string.IsNullOrEmpty(plaintext))
    {
        AnsiConsole.MarkupLine("[yellow]No stored session token — already logged out.[/]");
        return;
    }

    // Local mode: revoke the token in the embedded database.
    var tokens = sp.GetRequiredService<Sovrant.Runtime.Auth.ITokenService>();
    var resolved = await tokens.ResolveAsync(plaintext, ct).ConfigureAwait(false);
    if (resolved is not null)
    {
        var identity = sp.GetRequiredService<Sovrant.Runtime.Auth.IIdentityService>();
        await identity.LogoutAsync(resolved.Token.TokenId, ct).ConfigureAwait(false);
    }

    await store.DeleteAsync(CliTokenKey, ct).ConfigureAwait(false);
    AnsiConsole.MarkupLine("[green]Logged out.[/]");
});
root.Add(logoutCmd);

// ── 'whoami' subcommand ───────────────────────────────────────────────────────
var whoamiCmd = new Command("whoami", "Show the currently authenticated user.");
whoamiCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    var storage = sp.GetRequiredService<IStorageProvider>();
    await storage.InitializeAsync(ct).ConfigureAwait(false);

    var store = sp.GetRequiredService<ICredentialStore>();
    var remoteOpts = sp.GetService<SovrantRemoteOptions>();

    if (remoteOpts is not null)
    {
        // Remote mode: call the server's /v1/auth/me endpoint.
        var token = await store.RetrieveAsync(CliTokenKey, ct).ConfigureAwait(false)
            ?? remoteOpts.ApiToken;
        if (string.IsNullOrEmpty(token))
        {
            AnsiConsole.MarkupLine("[yellow]Not logged in. Run [bold]sovrant login[/] to authenticate.[/]");
            Environment.ExitCode = 1;
            return;
        }
        using var http = new HttpClient { BaseAddress = new Uri(remoteOpts.Url!.TrimEnd('/')) };
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var resp = await http.GetAsync(new Uri("/v1/auth/me", UriKind.Relative), ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            AnsiConsole.MarkupLine("[red]Stored token is invalid or expired. Run [bold]sovrant login[/] again.[/]");
            Environment.ExitCode = 1;
            return;
        }
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonDocument.Parse(json);
        var userId = doc.RootElement.TryGetProperty("user_id", out var u) ? u.GetString() : "unknown";
        var role = doc.RootElement.TryGetProperty("role", out var r) ? r.GetString() : "user";
        AnsiConsole.MarkupLine($"[bold]User:[/] {Markup.Escape(userId ?? "unknown")}");
        AnsiConsole.MarkupLine($"[bold]Role:[/] {Markup.Escape(role ?? "user")}");
        AnsiConsole.MarkupLine($"[bold]Server:[/] {Markup.Escape(remoteOpts.Url ?? "")}");
        return;
    }

    // Local mode: resolve via embedded token service.
    var plaintext = await store.RetrieveAsync(CliTokenKey, ct).ConfigureAwait(false);
    if (string.IsNullOrEmpty(plaintext))
    {
        AnsiConsole.MarkupLine("[yellow]Not logged in. Run [bold]sovrant login[/] to authenticate.[/]");
        Environment.ExitCode = 1;
        return;
    }

    var tokens = sp.GetRequiredService<Sovrant.Runtime.Auth.ITokenService>();
    var resolved = await tokens.ResolveAsync(plaintext, ct).ConfigureAwait(false);
    if (resolved is null)
    {
        AnsiConsole.MarkupLine("[red]Stored token is invalid or expired. Run [bold]sovrant login[/] again.[/]");
        Environment.ExitCode = 1;
        return;
    }

    AnsiConsole.MarkupLine($"[bold]User:[/] {Markup.Escape(resolved.Token.UserId)}");
    AnsiConsole.MarkupLine($"[bold]Role:[/] {Markup.Escape(resolved.Role)}");
    AnsiConsole.MarkupLine($"[bold]Token:[/] {Markup.Escape(resolved.Token.TokenId)}");
    AnsiConsole.MarkupLine($"[bold]Expires:[/] {Markup.Escape(resolved.Token.ExpiresAt?.ToString("u") ?? "never")}");
});
root.Add(whoamiCmd);

// ── 'workspace' subcommand group ─────────────────────────────────────────────
var workspaceCmd = new Command("workspace", "Inspect and manage workspaces.");

var wsListCmd = new Command("list", "List workspaces the current user belongs to.");
wsListCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    await ExplainingAsync(sp.GetService<SovrantRemoteOptions>(), async () =>
    {
        var storage = sp.GetRequiredService<IStorageProvider>();
        await storage.InitializeAsync(ct).ConfigureAwait(false);

        var wsSvc = sp.GetService<Sovrant.Runtime.Workspaces.IWorkspaceService>();
        if (wsSvc is null)
        {
            AnsiConsole.MarkupLine("[yellow]workspace commands are only available in embedded (local) mode.[/]");
            Environment.ExitCode = 1;
            return;
        }
        var userId = ResolveCliUserId(sp);

        var list = await wsSvc.ListForUserAsync(userId, ct).ConfigureAwait(false);
        if (list.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey]No workspaces found.[/]");
            return;
        }

        var table = new Table().AddColumns("Name", "Slug", "Type", "ID", "Created");
        foreach (var w in list)
        {
            table.AddRow(
                Markup.Escape(w.Name),
                Markup.Escape(w.Slug),
                Markup.Escape(w.Type.ToString()),
                Markup.Escape(w.WorkspaceId),
                w.CreatedAt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }
        AnsiConsole.Write(table);
    }).ConfigureAwait(false);
});
workspaceCmd.Add(wsListCmd);

var wsMembersWorkspaceIdArg = new Argument<string>("workspace-id") { Description = "Workspace ID or slug." };
var wsMembersCmd = new Command("members", "List members of a workspace.");
wsMembersCmd.Add(wsMembersWorkspaceIdArg);
wsMembersCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    var workspaceId = pr.GetValue(wsMembersWorkspaceIdArg)!;

    await using var sp = BuildServices(pr);
    await ExplainingAsync(sp.GetService<SovrantRemoteOptions>(), async () =>
    {
        var storage = sp.GetRequiredService<IStorageProvider>();
        await storage.InitializeAsync(ct).ConfigureAwait(false);

        var wsSvc = sp.GetService<Sovrant.Runtime.Workspaces.IWorkspaceService>();
        if (wsSvc is null)
        {
            AnsiConsole.MarkupLine("[yellow]workspace commands are only available in embedded (local) mode.[/]");
            Environment.ExitCode = 1;
            return;
        }

        var workspace = await wsSvc.GetAsync(workspaceId, ct).ConfigureAwait(false);
        if (workspace is null)
        {
            var userId = ResolveCliUserId(sp);
            var all = await wsSvc.ListForUserAsync(userId, ct).ConfigureAwait(false);
            workspace = all.FirstOrDefault(w =>
                string.Equals(w.Slug, workspaceId, StringComparison.OrdinalIgnoreCase));
        }

        if (workspace is null)
        {
            AnsiConsole.MarkupLine($"[red]Workspace '{Markup.Escape(workspaceId)}' not found.[/]");
            Environment.ExitCode = 1;
            return;
        }

        var members = await wsSvc.ListMembersAsync(workspace.WorkspaceId, ct).ConfigureAwait(false);
        if (members.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey]No members found.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"[bold]{Markup.Escape(workspace.Name)}[/] [grey]({Markup.Escape(workspace.WorkspaceId)})[/]");
        var wsTable = new Table().AddColumns("User ID", "Role", "Joined");
        foreach (var m in members)
        {
            wsTable.AddRow(
                Markup.Escape(m.UserId),
                Markup.Escape(m.Role.ToString()),
                m.JoinedAt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }
        AnsiConsole.Write(wsTable);
    }).ConfigureAwait(false);
});
workspaceCmd.Add(wsMembersCmd);
root.Add(workspaceCmd);

// ── 'init' subcommand ─────────────────────────────────────────────────────────
var initCmd = new Command("init", "Set up your account, model provider and model.");
initCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    if (sp.GetService<SovrantRemoteOptions>() is not null)
    {
        Fail(ConnectedMode.LocalOnly("Setup"));
        return;
    }
    if (!CliFailures.CanAsk("Setup needs a terminal. In a script, set LLM_BASE_URL, LLM_API_KEY and SOVRANT_MODEL."))
        return;

    if (!await RunSetupAsync(sp, ct).ConfigureAwait(false))
        Environment.ExitCode = 1;
});
root.Add(initCmd);

// ── 'doctor' subcommand ───────────────────────────────────────────────────────
var doctorCmd = new Command("doctor", "Check that the account, database, provider, model and tools work.");
doctorCmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    await using var sp = BuildServices(pr);
    if (ReportLocalOnly(sp, "'sovrant doctor'"))
        return;
    var account = await CliProviderSettings.InitializeAsync(sp, ServerSignOut.SessionTokenKey, ct).ConfigureAwait(false);
    if (pr.GetValue(modelOpt) is { } chosen)
        sp.GetRequiredService<SovrantConfig>().Model = chosen;
    using var http = new HttpClient();
    var doctor = new Doctor(sp, http, account, ServerSignOut.SessionTokenKey, Environment.GetEnvironmentVariable, Console.WriteLine);
    if (!await doctor.RunAsync(ct).ConfigureAwait(false))
        Environment.ExitCode = 1;
});
root.Add(doctorCmd);

// ── 'provider' subcommands ────────────────────────────────────────────────────
var providerCmd = new Command("provider", "List, add, switch or remove model providers.");
var providerNameArg = new Argument<string>("name") { Description = "A provider's name, as 'sovrant provider list' shows it." };
var providerKindArg = new Argument<string?>("kind")
    { Description = "openrouter, openai, google, deepseek, groq, mistral, \"together ai\", \"azure openai\", ollama, \"lm studio\" or custom.", Arity = ArgumentArity.ZeroOrOne };
var providerAddressOpt = new Option<string?>("--address") { Description = "The provider's address, for custom and Azure, or to override the usual one." };
var providerKeyStdinOpt = new Option<bool>("--key-stdin") { Description = "Read the API key from stdin." };

var providerListCmd = new Command("list", "Show the providers your account may use.");
providerListCmd.SetAction((pr, ct) => WithProvidersAsync(pr, ct, (p, _) => p.ListAsync(ct)));
providerCmd.Add(providerListCmd);

var providerAddCmd = new Command("add", "Add a provider (admins). In a script, give the kind, --model and --key-stdin.");
providerAddCmd.Add(providerKindArg);
providerAddCmd.Add(providerAddressOpt);
providerAddCmd.Add(providerKeyStdinOpt);
providerAddCmd.SetAction((pr, ct) => WithProvidersAsync(pr, ct, async (p, _) =>
    await p.AddAsync(pr.GetValue(providerKindArg), pr.GetValue(providerAddressOpt),
        pr.GetValue(providerKeyStdinOpt) ? await Console.In.ReadToEndAsync(ct).ConfigureAwait(false) : null,
        pr.GetValue(modelOpt), CanAskHere(), ct).ConfigureAwait(false)));
providerCmd.Add(providerAddCmd);

var providerUseCmd = new Command("use", "Switch to another provider.");
providerUseCmd.Add(providerNameArg);
providerUseCmd.SetAction((pr, ct) => WithProvidersAsync(pr, ct,
    (p, _) => p.UseAsync(pr.GetValue(providerNameArg)!, pr.GetValue(modelOpt), CanAskHere(), ct)));
providerCmd.Add(providerUseCmd);

var providerRemoveCmd = new Command("remove", "Remove a provider and its key (admins).");
providerRemoveCmd.Add(providerNameArg);
providerRemoveCmd.SetAction((pr, ct) => WithProvidersAsync(pr, ct, async (p, _) =>
    CliFailures.CanAsk("Removing a provider asks you to confirm.")
    && await p.RemoveAsync(pr.GetValue(providerNameArg)!, ct).ConfigureAwait(false)));
providerCmd.Add(providerRemoveCmd);
root.Add(providerCmd);

// ── REPL (default handler) ────────────────────────────────────────────────────
root.SetAction(async (ParseResult pr, CancellationToken ct) =>
{
    if (!await SetUpOnFirstRunAsync(pr, ct).ConfigureAwait(false))
        return;

    if (!await CheckApiKeyAsync(ct).ConfigureAwait(false))
        return;

    await using var sp = BuildServices(pr);
    var sessionId = pr.GetValue(sessionOpt);

    if (sp.GetService<SovrantRemoteOptions>() is { } remote)
    {
        var pool = sp.GetRequiredService<IRuntimeSessionPool>();
        Task<IConversationRuntime> NewChatAsync() => ConnectedMode.OpenAsync(pool, null, pr.GetValue(permModeOpt), ct);
        await RunConnectedAsync(sp, pr, remote,
            chat => RunReplAsync(chat, ConnectedMode.Commands(), null, ct, NewChatAsync, pr.GetValue(noStreamOpt)), ct).ConfigureAwait(false);
        return;
    }

    await InitAsync(sp, pr, ct).ConfigureAwait(false);
    var account = sp.GetRequiredService<CliAccount>();
    if (CanAskHere()
        && await CliSignIn.ForChatAsync(sp, new TerminalSetupPrompts(), ServerSignOut.SessionTokenKey, ct).ConfigureAwait(false) is { } signedIn)
    {
        account.UserId = signedIn;
        if (pr.GetValue(modelOpt) is { } chosen)
            sp.GetRequiredService<SovrantConfig>().Model = chosen;
        if (sp.GetRequiredService<SovrantConfig>().InactiveProviderReason is null)
            await sp.GetRequiredService<ISmartRouter>().InitializeAsync(ct).ConfigureAwait(false);
    }
    var inUse = await CliSignIn.UsingAsync(sp, account.UserId, ct).ConfigureAwait(false);
    var runtime = sp.GetRequiredService<IConversationRuntime>();
    if (sessionId is not null)
        await runtime.InitializeSessionAsync(sessionId, ownerUserId: null, ct).ConfigureAwait(false);
    var dispatcher = sp.GetRequiredService<SlashCommandDispatcher>();
    var cliUserId = ResolveCliUserId(sp);
    var usage = sp.GetRequiredService<TokenUsageTracker>();
    await RunReplAsync(runtime, dispatcher, cliUserId, ct, noStream: pr.GetValue(noStreamOpt), usage: usage, inUse: inUse).ConfigureAwait(false);
});

var parseResult = root.Parse(args);
parseResult.InvocationConfiguration.EnableDefaultExceptionHandler = false;
CliColor.Apply(parseResult.GetValue(noColorOpt), Environment.GetEnvironmentVariable);
// Checked here, not on the option: its validators don't run when a subcommand follows it.
if (CliPermissions.ModeError(parseResult.GetValue(permModeOpt)) is { } modeError)
{
    await Console.Error.WriteLineAsync(modeError.AsMemory(), CancellationToken.None).ConfigureAwait(false);
    return 1;
}
int parsed;
#pragma warning disable CA1031 // The last stop: whatever a command didn't handle is reported in words.
try
{
    parsed = await parseResult.InvokeAsync(parseResult.InvocationConfiguration, CancellationToken.None)
        .ConfigureAwait(false);
}
catch (Exception ex)
{
    var debug = string.Equals(Environment.GetEnvironmentVariable("SOVRANT_LOG_LEVEL"), "Debug", StringComparison.OrdinalIgnoreCase);
    return CliFailures.Report(ex, Console.Error, debug);
}
#pragma warning restore CA1031
// The actions report failure through Environment.ExitCode, which a returned 0 would override.
return parsed != 0 ? parsed : Environment.ExitCode;

// ── Local helpers ─────────────────────────────────────────────────────────────

static bool CanAskHere() => !Console.IsInputRedirected && AnsiConsole.Profile.Capabilities.Interactive;

// Runs a 'sovrant provider' command against this computer's saved settings.
async Task WithProvidersAsync(ParseResult pr, CancellationToken ct, Func<CliProviders, ServiceProvider, Task<bool>> run)
{
    await using var sp = BuildServices(pr);
    if (sp.GetService<SovrantRemoteOptions>() is not null)
    {
        Fail(ConnectedMode.LocalOnly("Managing providers"));
        return;
    }
    var account = await CliProviderSettings.InitializeAsync(sp, ServerSignOut.SessionTokenKey, ct).ConfigureAwait(false);
    using var http = new HttpClient();
    var providers = new CliProviders(sp, new TerminalSetupPrompts(), http, account, Environment.GetEnvironmentVariable);
    if (!await run(providers, sp).ConfigureAwait(false))
        Environment.ExitCode = 1;
}

async Task<bool> RunSetupAsync(ServiceProvider sp, CancellationToken ct)
{
    await sp.GetRequiredService<IStorageProvider>().InitializeAsync(ct).ConfigureAwait(false);
    using var http = new HttpClient();
    var setup = new FirstRunSetup(sp, new TerminalSetupPrompts(), http, ServerSignOut.SessionTokenKey, Environment.GetEnvironmentVariable);
    return await setup.RunAsync(ct).ConfigureAwait(false);
}

// A bare 'sovrant' with no account and no model to talk to starts setup. False when setup was stopped.
async Task<bool> SetUpOnFirstRunAsync(ParseResult pr, CancellationToken ct)
{
    if (Console.IsInputRedirected || !AnsiConsole.Profile.Capabilities.Interactive)
        return true;

    await using var sp = BuildServices(pr);
    if (sp.GetService<SovrantRemoteOptions>() is not null)
        return true;
    await sp.GetRequiredService<IStorageProvider>().InitializeAsync(ct).ConfigureAwait(false);
    var saved = await sp.GetRequiredService<ICredentialStore>().RetrieveAsync(CredentialKeys.LlmApiKey, ct).ConfigureAwait(false);
    if (ApiKeyValidator.Validate(ConfigLoader.Load(), saved) is null
        || await CliProviderSettings.HasSavedProviderAsync(sp, ct).ConfigureAwait(false)
        || !await FirstRunSetup.IsNeededAsync(sp, ct).ConfigureAwait(false))
        return true;

    if (await RunSetupAsync(sp, ct).ConfigureAwait(false))
        return true;
    Environment.ExitCode = 1;
    return false;
}

// A turn on this computer needs a model key. Connected to a server, the server has it.
async Task<bool> CheckApiKeyAsync(CancellationToken ct)
{
    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SOVRANT_SERVER_URL")))
        return true;

    var services = new ServiceCollection();
    services.AddSovrantStorage(BootstrapConfigLoader.Load(args));
    await using var provider = services.BuildServiceProvider();
    await provider.GetRequiredService<IStorageProvider>().InitializeAsync(ct).ConfigureAwait(false);
    var store = provider.GetRequiredService<ICredentialStore>();
    var mode = await store.RetrieveAsync(CredentialKeys.RuntimeMode, ct).ConfigureAwait(false);
    if (string.Equals(mode, "remote", StringComparison.OrdinalIgnoreCase))
        return true;

    var keyError = ApiKeyValidator.Validate(ConfigLoader.Load(), await store.RetrieveAsync(CredentialKeys.LlmApiKey, ct).ConfigureAwait(false));
    if (keyError is null)
        return true;

    // A saved provider needs no key here: it has its own, or runs on this computer without one.
    var runtimeServices = new ServiceCollection();
    runtimeServices.AddSovrantRuntime(ConfigLoader.Load(), BootstrapConfigLoader.Load(args));
    await using var runtime = runtimeServices.BuildServiceProvider();
    if (await CliProviderSettings.HasSavedProviderAsync(runtime, ct).ConfigureAwait(false))
        return true;

    AnsiConsole.MarkupLine("[red bold]Configuration Error[/]");
    AnsiConsole.WriteLine();
    AnsiConsole.WriteLine(keyError);
    Environment.ExitCode = 1;
    return false;
}

// Connects, opens the chat and runs <paramref name="run"/> on it. A connection problem is reported in words.
async Task RunConnectedAsync(ServiceProvider sp, ParseResult pr, SovrantRemoteOptions remote, Func<IConversationRuntime, Task> run, CancellationToken ct)
{
    // The server decides which model answers, so asking for another one must not be silently ignored.
    if (pr.GetValue(modelOpt) is not null || pr.GetValue(providerOpt) is not null)
    {
        Fail(ConnectedMode.LocalOnly("Choosing a model or provider"));
        return;
    }

    await ExplainingAsync(remote, async () =>
    {
        await InitAsync(sp, pr, ct).ConfigureAwait(false);
        var pool = sp.GetRequiredService<IRuntimeSessionPool>();
        await run(await ConnectedMode.OpenAsync(pool, pr.GetValue(sessionOpt), pr.GetValue(permModeOpt), ct).ConfigureAwait(false)).ConfigureAwait(false);
    }).ConfigureAwait(false);
}

// Runs <paramref name="action"/>; when connected, a connection problem is reported in words.
static async Task ExplainingAsync(SovrantRemoteOptions? remote, Func<Task> action)
{
    try
    {
        await action().ConfigureAwait(false);
    }
    catch (Exception ex) when (remote is not null && ConnectedMode.Explain(ex, remote.Url!) is not null)
    {
        Fail(ConnectedMode.Explain(ex, remote.Url!)!);
    }
}

bool ReportLocalOnly(IServiceProvider sp, string what)
{
    if (sp.GetService<SovrantRemoteOptions>() is null)
        return false;
    Fail(ConnectedMode.LocalOnly(what));
    return true;
}

static void Fail(string message)
{
    // stderr, so that --ci output stays JSON only.
    Console.Error.WriteLine(message);
    Environment.ExitCode = 1;
}

string ResolveCliUserId(IServiceProvider sp)
{
    // In remote mode there is no local ITokenService; use the stored token's user.
    // In embedded mode try the credential store, fall back to OS identity.
    var store = sp.GetService<Sovrant.Runtime.Mcp.ICredentialStore>();
    if (store is not null)
    {
        var plaintext = store.RetrieveAsync(CliTokenKey).GetAwaiter().GetResult();
        if (!string.IsNullOrEmpty(plaintext))
        {
            var tokens = sp.GetService<Sovrant.Runtime.Auth.ITokenService>();
            if (tokens is not null)
            {
                var resolved = tokens.ResolveAsync(plaintext).GetAwaiter().GetResult();
                if (resolved is not null) return resolved.Token.UserId;
            }
        }
    }
    return Environment.GetEnvironmentVariable("SOVRANT_USER_ID") ?? Environment.UserName;
}

ServiceProvider BuildServices(ParseResult pr)
{
    var config = ConfigLoader.Load();
    var bootstrap = BootstrapConfigLoader.Load(args);
    var ciMode = pr.GetValue(ciOpt);

    // Apply CLI overrides on top of file/env config.
    var model = pr.GetValue(modelOpt);
    var permModeRaw = pr.GetValue(permModeOpt);
    var dbPath = pr.GetValue(dbPathOpt);

    if (model is not null || permModeRaw is not null)
    {
        var pm = config.PermissionMode;
        if (permModeRaw is not null)
            Enum.TryParse(permModeRaw, ignoreCase: true, out pm);

        config = new SovrantConfig
        {
            Model = model ?? config.Model,
            MaxTokens = config.MaxTokens,
            PermissionMode = pm,
            BaseUrl = config.BaseUrl,
            ApiKey = config.ApiKey,
        };
    }

    if (dbPath is not null)
        bootstrap = bootstrap with { DbPath = dbPath };

    // ── Remote mode detection ─────────────────────────────────────────────────
    // Fast path: env var overrides credential store.
    var envServerUrl = Environment.GetEnvironmentVariable("SOVRANT_SERVER_URL");
    var remoteServerUrl = envServerUrl;
    string? remoteApiToken = null;

    if (string.IsNullOrEmpty(remoteServerUrl))
    {
        // Check credential store via minimal storage container.
        var minServices = new ServiceCollection();
        minServices.AddSovrantStorage(bootstrap);
        // The SQLite provider can only be disposed asynchronously.
        var minSp = minServices.BuildServiceProvider();
        try
        {
            var storage = minSp.GetRequiredService<IStorageProvider>();
            storage.InitializeAsync().GetAwaiter().GetResult();
            var store = minSp.GetRequiredService<ICredentialStore>();
            var mode = store.RetrieveAsync(CredentialKeys.RuntimeMode).GetAwaiter().GetResult();
            if (string.Equals(mode, "remote", StringComparison.OrdinalIgnoreCase))
            {
                remoteServerUrl = store.RetrieveAsync(CredentialKeys.RemoteServerUrl).GetAwaiter().GetResult();
                remoteApiToken = store.RetrieveAsync(CredentialKeys.RemoteApiToken).GetAwaiter().GetResult();
            }
        }
        finally
        {
            minSp.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
    else
    {
        remoteApiToken = Environment.GetEnvironmentVariable("SOVRANT_API_TOKEN");
    }

    var isRemote = !string.IsNullOrEmpty(remoteServerUrl);

    var services = new ServiceCollection();

    if (ciMode)
    {
        // CI mode: suppress all console logging — output is JSON only.
        services.AddLogging(b => b.AddSovrantLogging(
            consoleMinOverride: LogLevel.None,
            logFileOverride: bootstrap.LogFile));
    }
    else
    {
        // Default console to Warning in CLI so logs don't pollute the REPL.
        // File logging always uses the configured SOVRANT_LOG_LEVEL (default: Information).
        // Users can override with SOVRANT_LOG_LEVEL=Debug to see console debug output too.
        var explicitLevel = Environment.GetEnvironmentVariable("SOVRANT_LOG_LEVEL");
        services.AddLogging(b => b.AddSovrantLogging(
            consoleMinOverride: string.IsNullOrEmpty(explicitLevel) ? LogLevel.Warning : null,
            logFileOverride: bootstrap.LogFile)
            // stdout is for the reply, so log lines go to stderr.
            .Services.Configure<ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace));
    }

    if (isRemote)
    {
        var remoteOptions = new SovrantRemoteOptions { Url = remoteServerUrl, ApiToken = remoteApiToken };
        // Questions from the server are put to the person here. In --ci nobody is there, so they are refused.
        if (!ciMode)
        {
            services.AddSingleton<Sovrant.Tools.Shell.ShellEnvironment>();
            services.AddSingleton<IToolConfirmationHandler, InteractiveConfirmationHandler>();
        }
        services.AddSovrantClient(remoteOptions);
        // Also register storage so login/logout/whoami can access the credential store.
        services.AddSovrantStorage(bootstrap);
    }
    else
    {
        services.AddSovrantRuntime(config, bootstrap);
        services.AddSovrantTools();
        services.AddSingleton<Sovrant.Runtime.Folders.CommandLineWorkingDirectory>();
        services.AddMicrosoftAgentEngine();
        services.AddOrchestrationSystem();
        services.AddSovrantCommands();
        // The command line's /model and /provider choose; the apps' versions of them only report.
        services.AddSingleton<CliAccount>();
        if (!ciMode)
        {
            services.AddSingleton<ISlashCommand, CliModelCommand>();
            services.AddSingleton<ISlashCommand, CliProviderCommand>();
        }

        if (ciMode)
        {
            // CI mode uses CiPermissionPolicy — auto-approves edits and shell, denies unknown destructive ops.
            if (CliPermissions.ForCi(config.PermissionMode) is { } ciPolicy)
                services.AddSingleton(ciPolicy);
            services.AddSingleton(new Sovrant.Runtime.Folders.CommandLineWriteLimit(Directory.GetCurrentDirectory()));
            // No interactive input in CI — use a no-op provider that returns empty strings.
            services.AddSingleton<IUserInputProvider, CiUserInputProvider>();
        }
        else
        {
            // Replace the null input provider with the real console one.
            services.AddSingleton<IUserInputProvider, ConsoleUserInputProvider>();
            // Replace the default deny-all confirmation handler with the interactive one.
            services.AddSingleton<IToolConfirmationHandler, InteractiveConfirmationHandler>();
            // Replace the null swarm reporter with the CLI one for live progress.
            services.AddSingleton<Sovrant.Tools.Swarm.ISwarmProgressReporter, CliSwarmProgressReporter>();
        }
    }

    var sp = services.BuildServiceProvider();

    if (!isRemote)
    {
        // Seed the tool registry with all discovered ITool implementations.
        sp.GetRequiredService<ToolRegistrar>().RegisterAll();
    }

    return sp;
}

async Task InitAsync(ServiceProvider sp, ParseResult pr, CancellationToken ct)
{
    var signalR = sp.GetService<SignalRStreamingClient>();
    if (signalR is not null)
    {
        // Remote mode: connect to server and refresh tool list.
        await signalR.EnsureConnectedAsync(ct).ConfigureAwait(false);
        var toolRegistry = sp.GetService<RemoteToolRegistry>();
        if (toolRegistry is not null)
            await toolRegistry.RefreshAsync(ct).ConfigureAwait(false);
        return;
    }

    // Load the configured provider and connect MCP servers first, so the ping goes to that provider.
    sp.GetRequiredService<CliAccount>().UserId =
        await CliProviderSettings.InitializeAsync(sp, ServerSignOut.SessionTokenKey, ct).ConfigureAwait(false);

    // --model wins over the saved and environment defaults that loading just applied.
    if (pr.GetValue(modelOpt) is { } chosenModel)
        sp.GetRequiredService<SovrantConfig>().Model = chosenModel;

    // Local mode: ping all providers, populate health and latency data. Not with the provider
    // switched off, when there is no address to ping.
    var router = sp.GetRequiredService<ISmartRouter>();
    if (sp.GetRequiredService<SovrantConfig>().InactiveProviderReason is null)
        await router.InitializeAsync(ct).ConfigureAwait(false);

    // Pin to a specific provider if requested.
    var providerName = pr.GetValue(providerOpt);
    if (providerName is not null)
        await router.PinProviderAsync(providerName, ct).ConfigureAwait(false);
}
