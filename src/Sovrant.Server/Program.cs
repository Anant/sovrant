using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using Sovrant.Engine.Microsoft;
using Sovrant.Api.Auth;
using Sovrant.Api.Config;
using Sovrant.Agents;
using Sovrant.Runtime;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;
using Sovrant.Server.Auth;
using Sovrant.Server.Permissions;
using Sovrant.Server.Routes;
using Sovrant.Server.ServerConfig;
using Sovrant.Server.Webhooks;
using Sovrant.Runtime.Logging;
using Sovrant.Mcp;
using Sovrant.Tools;
using Sovrant.Tools.Extended;

// ── Configuration ─────────────────────────────────────────────────────────────
var bootstrapConfig = BootstrapConfigLoader.Load(args);
var sovrantConfig = ConfigLoader.Load();
var apiConfig = ConfigLoader.BuildConfiguration();
var credentials = CredentialConfig.Resolve(apiConfig);

var serverPort = int.TryParse(
    Environment.GetEnvironmentVariable("SOVRANT_PORT"), out var p) ? p : 5200;

const int DefaultServerHttpsPort = 5443;
var serverHttpsPort = bootstrapConfig.GetHttpsPort(DefaultServerHttpsPort);

// ── Builder ───────────────────────────────────────────────────────────────────
var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(o =>
{
    // This machine only, unless SOVRANT_BIND opens it up.
    var bind = Environment.GetEnvironmentVariable("SOVRANT_BIND");
    Sovrant.Server.ListenAddress.Listen(o, bind, serverPort);
    if (bootstrapConfig.HasTls)
    {
        Sovrant.Server.ListenAddress.Listen(o, bind, serverHttpsPort, listenOpts =>
        {
            if (!string.IsNullOrEmpty(bootstrapConfig.TlsKeyPath))
                listenOpts.UseHttps(X509Certificate2.CreateFromPemFile(bootstrapConfig.TlsCertPath!, bootstrapConfig.TlsKeyPath));
            else
                listenOpts.UseHttps(bootstrapConfig.TlsCertPath!, bootstrapConfig.TlsCertPassword);
        });
    }
    o.Limits.MaxRequestBodySize = 10 * 1024 * 1024; // 10 MB
    o.Limits.MaxRequestLineSize = 16 * 1024;         // 16 KB
});

builder.Services.AddLogging(b => b.AddSovrantLogging(logFileOverride: bootstrapConfig.LogFile));

if (bootstrapConfig.HasTls)
    builder.Services.AddHttpsRedirection(o => o.HttpsPort = serverHttpsPort);

// Mutable runtime config — single source of truth for live config changes.
// LlmApiKey lives in the encrypted credential store, not here.
var mutableConfig = new MutableServerConfig(
    model: sovrantConfig.Model,
    llmBaseUrl: credentials.LlmBaseUrl,
    permissionMode: PermissionMode.DontAsk);   // server default: never prompt

builder.Services.AddSingleton(mutableConfig);

// Core runtime (providers + router + session store + conversation runtime).
builder.Services.AddSovrantRuntime(sovrantConfig, bootstrapConfig);

// Override IAuthProvider, IPermissionPolicy, and IPermissionModeAccessor with mutable variants.
// In Microsoft DI the last registration wins for GetRequiredService<T>().
builder.Services.AddSingleton<IAuthProvider, MutableApiKeyAuthProvider>();
builder.Services.AddSingleton<IPermissionModeAccessor, SessionAwarePermissionModeAdapter>();
builder.Services.AddSingleton<IPermissionPolicy, MutablePermissionPolicy>();

// Questions to the person travel over the chat hub; everything else that needs approval is refused (Phase 161).
builder.Services.AddSingleton<Sovrant.Server.Hubs.HubApprovals>();
builder.Services.AddSingleton<IToolConfirmationHandler>(sp => sp.GetRequiredService<Sovrant.Server.Hubs.HubApprovals>());
// Phase 163: AG-UI turns that wait for an answer.
builder.Services.AddSingleton<Sovrant.Server.AgUi.AgUiRuns>();

// ILogger (non-generic) needed by typed HTTP client providers.
builder.Services.AddSingleton<ILogger>(sp =>
    sp.GetRequiredService<ILoggerFactory>().CreateLogger("Sovrant.Server"));

// Tools.
builder.Services.AddSovrantTools();
builder.Services.AddMicrosoftAgentEngine();

// Orchestration system.
builder.Services.AddOrchestrationSystem();

// MCP server over HTTP/SSE transport (opt-in via SOVRANT_MCP_HTTP=true).
var mcpHttpEnabled = string.Equals(
    Environment.GetEnvironmentVariable("SOVRANT_MCP_HTTP"), "true", StringComparison.OrdinalIgnoreCase);
if (mcpHttpEnabled)
{
    builder.Services.AddMcpServer(McpServerSetup.ConfigureMcpServerOptions)
        // Version 2 of the SDK is stateless unless told otherwise. Resource subscriptions and the
        // logging level need a session, so keep sessions as before.
        .WithHttpTransport(o => o.Stateless = false)
        .AddSovrantMcpHandlers();
}

// AskUserQuestion cannot pause an HTTP stream — return a fixed message instead.
builder.Services.AddSingleton<IUserInputProvider, HttpUserInputProvider>();

// Named HttpClient for per-request scoped providers (Phase 9).
builder.Services.AddHttpClient("ScopedProvider");
builder.Services.AddHttpClient("ProviderProbe", client => client.Timeout = TimeSpan.FromSeconds(10));

// Named HttpClient for webhook callback delivery (Phase 12).
builder.Services.AddHttpClient("WebhookCallback", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
})
// Checked again when the connection is made, so redirects and DNS rebinding cannot reach private addresses.
.ConfigurePrimaryHttpMessageHandler(Sovrant.Tools.Core.OutboundAddressGuard.CreateHandler);
builder.Services.AddSingleton<WebhookCallbackService>();

// Session eviction background service — TTL sweep + LRU cap (Phase 9.1).
builder.Services.AddHostedService<Sovrant.Server.SessionEvictionService>();

// Workflow scheduler — polls Planning/Running workflows and advances them
// without waiting for a human or agent to explicitly ask (Phase 129).
builder.Services.AddHostedService<Sovrant.Server.WorkflowSchedulerService>();

// SignalR for real-time web frontend streaming (Phase 61).
builder.Services.AddSignalR()
    .AddJsonProtocol(o =>
    {
        o.PayloadSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
    });

// Middleware.
builder.Services.AddSingleton<BearerTokenMiddleware>();
builder.Services.AddSingleton<Sovrant.Server.Middleware.TurnModel>();
// Each conversation goes to the provider its owner picked.
Sovrant.Runtime.Conversation.SessionProviderRoutingExtensions.AddSessionProviderRouting(builder.Services);
builder.Services.AddSingleton<RequestLoggingMiddleware>();

// IPrincipalAccessor — reads the authenticated caller from HttpContext.Items.
builder.Services.AddHttpContextAccessor();
// Phase 145 Part D: Server is hosted and multi-user, so file/shell tools are off for everyone unless an
// admin allows them (Governance), members also need the member switch, and blocked tools are hidden from
// the model. The caller comes from the ambient principal set per request / per job.
Sovrant.Runtime.Tools.HostToolPolicyExtensions.AddHostToolPolicy(builder.Services, sp => new Sovrant.Runtime.Tools.MemberHostToolPolicy(
    Sovrant.Runtime.Auth.AmbientPrincipal.Accessor,
    sp.GetService<Sovrant.Runtime.Workspaces.IWorkspaceSettingsStore>()));
builder.Services.AddScoped<Sovrant.Runtime.Auth.IPrincipalAccessor, Sovrant.Server.Auth.HttpContextPrincipalAccessor>();

// CORS — configurable via SOVRANT_CORS_ORIGINS (comma-separated); falls back to localhost defaults.
var defaultCorsOrigins = new[]
{
    "http://localhost",
    "http://localhost:3000",
    "http://localhost:5100",
    "http://localhost:5173",
    "http://localhost:8080",
    "http://127.0.0.1",
    "http://127.0.0.1:3000",
    "http://127.0.0.1:5100",
    $"https://localhost:{serverHttpsPort}",
    $"https://127.0.0.1:{serverHttpsPort}",
    "http://127.0.0.1:5173",
    "http://127.0.0.1:8080",
};
var corsOriginsEnv = Environment.GetEnvironmentVariable("SOVRANT_CORS_ORIGINS");
var corsOrigins = !string.IsNullOrWhiteSpace(corsOriginsEnv)
    ? corsOriginsEnv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    : defaultCorsOrigins;

builder.Services.AddCors(o => o.AddDefaultPolicy(policy =>
    policy
        .WithOrigins(corsOrigins)
        .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
        .WithHeaders("Content-Type", "Accept", "Authorization", "X-Session-Id", "X-Workspace-Id", "X-Project-Id", "X-Folder-Id")
        .AllowCredentials()));

// Rate limiting. "per-session" is keyed on the signed-in user (not on a header the client chooses);
// "auth" covers the unauthenticated sign-in routes and is keyed on the client address.
var rateLimitRpm = int.TryParse(
    Environment.GetEnvironmentVariable("SOVRANT_RATE_LIMIT_RPM"), out var rpm) ? rpm : 60;
var authRateLimitRpm = int.TryParse(
    Environment.GetEnvironmentVariable("SOVRANT_AUTH_RATE_LIMIT_RPM"), out var authRpm) ? authRpm : 20;

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("per-session", httpContext => PerMinute(
        httpContext.GetUserId()
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? httpContext.Connection.Id,
        rateLimitRpm));
    options.AddPolicy("auth", httpContext => PerMinute(
        httpContext.Connection.RemoteIpAddress?.ToString() ?? httpContext.Connection.Id,
        authRateLimitRpm));

    static RateLimitPartition<string> PerMinute(string key, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });
});

// ── App pipeline ──────────────────────────────────────────────────────────────
// Phase 144 (GitHub #33): behind a reverse proxy, trust X-Forwarded-* from known proxies.
Sovrant.Hosting.ForwardedHeadersSetup.Configure(builder.Services,
    Environment.GetEnvironmentVariable(Sovrant.Hosting.ForwardedHeadersSetup.TrustedProxiesVariable));

var app = builder.Build();
// First in the pipeline, so HTTPS redirection, rate limiting and logging see the real client.
app.UseForwardedHeaders();

if (bootstrapConfig.HasTls)
    app.UseHttpsRedirection();

app.UseCors();
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseMiddleware<BearerTokenMiddleware>();
// After authentication, so limits can be keyed on the signed-in user.
app.UseRateLimiter();
app.UseMiddleware<Sovrant.Server.Middleware.ETagMiddleware>();
app.UseMiddleware<Sovrant.Server.Middleware.WorkspaceContextMiddleware>();
app.UseMiddleware<Sovrant.Server.Middleware.ProjectContextMiddleware>();
app.UseMiddleware<Sovrant.Server.Middleware.ProviderAccessMiddleware>();

// Health check — unauthenticated so load balancers / monitors can ping it.
// Phase 42.5 — also reports DB schema/liveness so operators can detect
// a "running but DB broken" state. The DB probe is a cheap COUNT against
// schema_version; any failure flips db.status to "error". No file path or error text:
// the caller is anonymous (the storage provider logs the reason).
app.MapGet("/health", (IStorageProvider storage) =>
{
    var health = storage.CheckHealth();
    var overall = health.Ok ? "ok" : "degraded";
    return Results.Ok(new
    {
        status = overall,
        db = new
        {
            status = health.Ok ? "ok" : "error",
            schema_version = health.SchemaVersion,
        },
    });
});

// Run DB migrations BEFORE the first GetRequiredService() that touches a
// table. ToolRegistrar's DI graph transitively resolves SwarmConfig, whose
// factory synchronously queries workspace_settings; on a fresh install that
// table does not yet exist and the resolution throws. InitializeRuntimeAsync
// (below) calls storage.InitializeAsync() too — that call is a no-op once
// migrations have already run, so the duplicate is safe.
await app.Services.GetRequiredService<IStorageProvider>().InitializeAsync().ConfigureAwait(false);

// Seed tool registry.
app.Services.GetRequiredService<ToolRegistrar>().RegisterAll();

// Connect MCP servers if configured.
await app.Services.InitializeRuntimeAsync().ConfigureAwait(false);

// Env API keys (LLM_API_KEY, …) are imported by InitializeRuntimeAsync above (Phase 144).

// Phase 88-C — re-sync MutableServerConfig from SovrantConfig now that
// InitializeRuntimeAsync's ApplyUserPreferencesAsync has populated it from
// the DB. The mutableConfig built earlier (line ~42) was seeded from the
// JSON file; this overwrite makes sure the running server uses the user's
// saved DB values on boots after the migrator renamed settings.json.
mutableConfig.Model = sovrantConfig.Model;
if (sovrantConfig.BaseUrl is not null)
    mutableConfig.LlmBaseUrl = sovrantConfig.BaseUrl.ToString();
// What an admin set with PUT /v1/config wins over both.
await SavedServerSettings.ApplyAsync(
    app.Services.GetRequiredService<Sovrant.Runtime.Workspaces.IWorkspaceSettingsStore>(), mutableConfig, sovrantConfig).ConfigureAwait(false);

// First-run hint — log a startup message when no users exist yet.
var identityService = app.Services.GetRequiredService<Sovrant.Runtime.Auth.IIdentityService>();
if (await identityService.IsFirstRunAsync().ConfigureAwait(false))
    app.Logger.LogInformation("No users configured — visit POST /v1/auth/register to create the first admin account.");

// Routes.
AuthRoutes.Map(app);
ChatRoutes.Map(app);
AgUiRoutes.Map(app);
ConfigRoutes.Map(app);
StatusRoutes.Map(app);
ModelsRoutes.Map(app);
SessionRoutes.Map(app);
SessionFolderRoutes.Map(app);
DiskFolderRoutes.Map(app);
ChatFileRoutes.Map(app);
ProjectFileRoutes.Map(app);
CodeFolderRoutes.Map(app);
GovernanceRoutes.Map(app);
ProviderRoutes.Map(app);
UsageRoutes.Map(app);
WebhookRoutes.Map(app);
McpAuthRoutes.Map(app);
McpServerRoutes.Map(app);
McpTrustRoutes.Map(app);
EvalRoutes.Map(app);
SwarmRoutes.Map(app);
EngineRoutes.Map(app);
WorkflowRoutes.Map(app);
TeamRoutes.Map(app);
ArtifactRoutes.Map(app);
ToolRegistryRoutes.Map(app);
SkillRegistryRoutes.Map(app);
KnowledgeAuthoringRoutes.Map(app);
AgentTemplateRoutes.Map(app);
WorkspaceRoutes.Map(app);
ProjectRoutes.Map(app);
LibraryRoutes.Map(app);
TeamSkillRoutes.Map(app);
UserRoutes.Map(app);
MeRoutes.Map(app);
CostRoutes.Map(app);
CommandCenterRoutes.Map(app);
UserDashboardRoutes.Map(app);
PrivacyRoutes.Map(app);

// SignalR hub for real-time web frontend streaming (Phase 61).
app.MapHub<Sovrant.Server.Hubs.ChatHub>("/hubs/chat");

// MCP HTTP/SSE endpoint (only when SOVRANT_MCP_HTTP=true).
if (mcpHttpEnabled)
{
    app.MapMcp("/mcp");
    app.Logger.LogInformation("MCP HTTP/SSE endpoint enabled at /mcp");
}

Sovrant.Server.ServerLog.LogServerReady(app.Logger, serverPort);

await app.RunAsync().ConfigureAwait(false);

// ── Expose the implicit Program class for WebApplicationFactory<Program> ─────
/// <summary>Enables integration tests via <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program { }

// ── Inline types (top-level-statement scope) ──────────────────────────────────

/// <summary>
/// Returns a fixed message when the engine asks for user input mid-turn over HTTP.
/// The AskUserQuestion tool cannot pause an SSE stream waiting for a response.
/// </summary>
internal sealed class HttpUserInputProvider : IUserInputProvider
{
    public Task<string> AskAsync(string question, CancellationToken ct = default) =>
        Task.FromResult(
            "[User input is not available in server mode. Please proceed without it.]");
}
