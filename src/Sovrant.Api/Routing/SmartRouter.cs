using Microsoft.Extensions.Logging;
using Sovrant.Api.Capabilities;
using Sovrant.Api.Config;
using Sovrant.Api.Providers;
using Sovrant.Api.Types;

namespace Sovrant.Api.Routing;

/// <summary>
/// Intelligent multi-provider router. Pings all providers on startup, scores them
/// by latency/cost/health, routes each request to the optimal provider, and
/// falls back automatically on failure. Ported from smart_router.py.
/// </summary>
public sealed class SmartRouter : ISmartRouter, IAsyncDisposable, IDisposable
{
    private readonly IReadOnlyList<ProviderInfo> _providers;
    private readonly Dictionary<string, ProviderInfo> _providersByName;
    private readonly RouterOptions _options;
    private readonly HttpClient _httpClient;
    private readonly ILogger<SmartRouter> _logger;
    private readonly IModelCapabilityRegistry? _capabilityRegistry;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly List<Task> _recheckTasks = [];
    private bool _initialized;
    private volatile string? _pinnedProviderName;

    private static readonly Action<ILogger, string, double, int, Exception?> _logProviderOk =
        LoggerMessage.Define<string, double, int>(LogLevel.Information, new EventId(1, "ProviderOk"),
            "SmartRouter: {Provider} OK ({LatencyMs:F0}ms, status={Status})");
    private static readonly Action<ILogger, string, Exception?> _logProviderUnhealthy =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(2, "ProviderUnhealthy"),
            "SmartRouter: {Provider} unhealthy or unreachable.");
    private static readonly Action<ILogger, string, string, Exception?> _logRouting =
        LoggerMessage.Define<string, string>(LogLevel.Debug, new EventId(3, "Routing"),
            "SmartRouter: routing to {Provider} (strategy={Strategy})");
    private static readonly Action<ILogger, string, double, Exception?> _logHighErrorRate =
        LoggerMessage.Define<string, double>(LogLevel.Warning, new EventId(4, "HighErrorRate"),
            "SmartRouter: {Provider} error rate high ({Rate:P0}), marking unhealthy.");
    private static readonly Action<ILogger, string, Exception?> _logProviderRecovered =
        LoggerMessage.Define<string>(LogLevel.Information, new EventId(5, "ProviderRecovered"),
            "SmartRouter: {Provider} recovered, re-adding to pool.");
    private static readonly Action<ILogger, Exception?> _logAllUnhealthyFallback =
        LoggerMessage.Define(LogLevel.Warning, new EventId(6, "AllUnhealthyFallback"),
            "SmartRouter: all providers failed health check — routing to configured providers anyway. Check DNS/network if this persists.");

    /// <summary>Initializes a new instance of <see cref="SmartRouter"/>.</summary>
    /// <param name="providers">The list of providers to manage.</param>
    /// <param name="options">
    /// Live-mutable router options. The router reads <see cref="RouterOptions.Mode"/>
    /// and <see cref="RouterOptions.Strategy"/> on each routing decision so the Settings
    /// UI can hot-swap values without rebuilding DI.
    /// </param>
    /// <param name="httpClient">HTTP client used for health-check pings.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="capabilityRegistry">
    /// Optional model capability registry for normalizing model IDs on
    /// inbound requests. When provided, the router calls
    /// <see cref="IModelCapabilityRegistry.Normalize"/> on each request's
    /// model before routing.
    /// </param>
    public SmartRouter(
        IReadOnlyList<ProviderInfo> providers,
        RouterOptions options,
        HttpClient httpClient,
        ILogger<SmartRouter> logger,
        IModelCapabilityRegistry? capabilityRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(logger);
        _providers = providers;
        _providersByName = providers.ToDictionary(p => p.Provider.Name, StringComparer.OrdinalIgnoreCase);
        _options = options;
        _httpClient = httpClient;
        _logger = logger;
        _capabilityRegistry = capabilityRegistry;
    }

    /// <inheritdoc/>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await Task.WhenAll(_providers.Select(p => PingAsync(p, ct))).ConfigureAwait(false);
        _initialized = true;
    }

    /// <inheritdoc/>
    public Task<ILlmProvider> RouteAsync(MessagesRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);

        // Normalize the model ID via the capability registry (Phase 54).
        if (_capabilityRegistry is not null && !string.IsNullOrEmpty(req.Model))
        {
            var normalized = _capabilityRegistry.Normalize(req.Model);
            if (!string.Equals(normalized, req.Model, StringComparison.Ordinal))
                req = req with { Model = normalized };
        }

        return Task.FromResult(SelectProvider(req));
    }

    /// <inheritdoc/>
    public Task PinProviderAsync(string? providerName, CancellationToken ct = default)
    {
        if (providerName is not null)
        {
            if (!_providersByName.ContainsKey(providerName) && string.Equals(providerName, "ollama", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Ollama isn't enabled for this workspace. An admin can add an Ollama provider (Admin → Providers) " +
                    "and enable it for the workspace; Sovrant then reaches Ollama through that provider's base URL.");
            if (!_providersByName.ContainsKey(providerName))
                throw new InvalidOperationException(
                    $"Provider '{providerName}' is not configured. " +
                    $"Known providers: {string.Join(", ", _providers.Select(p => p.Provider.Name))}");
        }
        _pinnedProviderName = providerName;
        return Task.CompletedTask;
    }

    /// <summary>Core provider selection logic.</summary>
    private ILlmProvider SelectProvider(MessagesRequest req)
    {
        // An explicit pin always wins, even when the pinned provider is currently
        // unhealthy. Falling through to cost/latency-based auto-selection here would
        // silently reroute the user to a provider they never chose (e.g. a local
        // Ollama instance that isn't even running) instead of surfacing the pinned
        // provider's real error. Only the "no pin" (auto) path does scored selection.
        var pinned = _pinnedProviderName;
        if (pinned is not null && _providersByName.TryGetValue(pinned, out var pinnedInfo))
        {
            _logRouting(_logger, pinnedInfo.Provider.Name, pinnedInfo.Healthy ? "pinned" : "pinned-unhealthy", null);
            return pinnedInfo.Provider;
        }

        var available = _providers.Where(p => p.Healthy).ToList();
        if (available.Count == 0)
        {
            if (_providers.Count == 0)
                throw new InvalidOperationException("SmartRouter: no providers configured.");
            _logAllUnhealthyFallback(_logger, null);
            available = _providers.ToList();
        }
        // Read live-mutable values once per call so a Settings-UI swap is picked up
        // by the very next request without rebuilding DI.
        var mode = _options.Mode;
        var strategy = _options.Strategy;
        var selected = mode == RouterMode.Fixed
            ? available[0]
            : available.MinBy(p => p.Score(strategy))!;

        _logRouting(_logger, selected.Provider.Name, strategy.ToString(), null);
        return selected.Provider;
    }

    /// <inheritdoc/>
    public Task RecordResultAsync(string providerName, bool success, double durationMs, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(providerName);
        if (!_providersByName.TryGetValue(providerName, out var info))
            return Task.CompletedTask;

        info.IncrementRequests();
        if (success)
        {
            info.UpdateAvgLatency(durationMs);
        }
        else
        {
            info.IncrementErrors();
            if (info.RequestCount >= 3 && info.ErrorRate > 0.7)
            {
                _logHighErrorRate(_logger, providerName, info.ErrorRate, null);
                info.Healthy = false;
                var recheckTask = RecheckAsync(info, TimeSpan.FromSeconds(60), _shutdownCts.Token);
                lock (_recheckTasks) { _recheckTasks.Add(recheckTask); }
            }
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public IReadOnlyList<ProviderStatus> GetStatus()
    {
        var strategy = _options.Strategy;
        return _providers.Select(p => new ProviderStatus(
            p.Provider.Name,
            p.Healthy,
            Math.Round(p.AvgLatencyMs, 1),
            p.CostPer1kTokens,
            p.RequestCount,
            p.ErrorCount,
            p.ErrorRate.ToString("P1", System.Globalization.CultureInfo.InvariantCulture),
            p.Healthy
                ? Math.Round(p.Score(strategy), 3).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "N/A"
        )).ToList();
    }

    private async Task PingAsync(ProviderInfo info, CancellationToken ct)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var baseUri = new Uri(info.Provider.BaseUrl.ToString().TrimEnd('/') + "/");
            var pingUri = new Uri(baseUri, info.PingPath.TrimStart('/'));
            using var resp = await _httpClient.GetAsync(pingUri, ct).ConfigureAwait(false);
            var elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            int statusCode = (int)resp.StatusCode;
            if (statusCode is 200 or 400 or 401 or 403)
            {
                info.Healthy = true;
                info.LatencyMs = elapsedMs;
                info.AvgLatencyMs = elapsedMs;
                _logProviderOk(_logger, info.Provider.Name, elapsedMs, statusCode, null);
            }
            else
            {
                info.Healthy = false;
                _logProviderUnhealthy(_logger, info.Provider.Name, null);
            }
        }
        catch (HttpRequestException ex)
        {
            info.Healthy = false;
            // Suppress full stack trace for connection-refused — it's just a provider not running.
            var inner = ex.InnerException;
            bool isConnRefused = inner is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused };
            _logProviderUnhealthy(_logger, info.Provider.Name, isConnRefused ? null : ex);
        }
        catch (TaskCanceledException ex)
        {
            info.Healthy = false;
            _logProviderUnhealthy(_logger, info.Provider.Name, ex);
        }
        catch (UriFormatException ex)
        {
            info.Healthy = false;
            _logProviderUnhealthy(_logger, info.Provider.Name, ex);
        }
    }

    private async Task RecheckAsync(ProviderInfo info, TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            await PingAsync(info, ct).ConfigureAwait(false);
            if (info.Healthy)
            {
                _logProviderRecovered(_logger, info.Provider.Name, null);
            }
        }
        catch (OperationCanceledException) { /* expected on shutdown */ }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _shutdownCts.CancelAsync().ConfigureAwait(false);
        Task[] tasks;
        lock (_recheckTasks) { tasks = [.. _recheckTasks]; }
        // Give the re-checks five seconds to finish; a timeout or cancellation is fine during shutdown.
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5))
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        _shutdownCts.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _shutdownCts.Cancel();
        Task[] tasks;
        lock (_recheckTasks) { tasks = [.. _recheckTasks]; }
        try { Task.WhenAll(tasks).Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { /* timeout — acceptable during shutdown */ }
        _shutdownCts.Dispose();
    }
}
