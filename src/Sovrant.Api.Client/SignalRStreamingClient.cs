using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Client.Remote;

/// <summary>
/// Manages the SignalR connection to the Sovrant server's <c>/hubs/chat</c> endpoint.
/// Provides streaming turn execution and handles reconnection with exponential backoff.
/// </summary>
public sealed class SignalRStreamingClient : IAsyncDisposable
{
    private readonly HubConnection _connection;
    private readonly RemoteConnectionState _connectionState;
    private readonly ILogger<SignalRStreamingClient> _logger;

    public SignalRStreamingClient(
        SovrantRemoteOptions options,
        RemoteConnectionState connectionState,
        ILogger<SignalRStreamingClient> logger)
    {
        _connectionState = connectionState;
        _logger = logger;

        var hubUrl = $"{options.Url?.TrimEnd('/')}/hubs/chat";

        _connection = new HubConnectionBuilder()
            .WithUrl(hubUrl, httpOptions =>
            {
                // Lambda reads options.ApiToken at call time so token hot-swap works after re-auth.
                httpOptions.AccessTokenProvider = () => Task.FromResult(options.ApiToken);
            })
            .WithAutomaticReconnect(BuildRetryPolicy(options.SignalR))
            .Build();

        _connection.Reconnecting += _ =>
        {
            _connectionState.Status = ConnectionStatus.Reconnecting;
            return Task.CompletedTask;
        };

        _connection.Reconnected += _ =>
        {
            _connectionState.Status = ConnectionStatus.Connected;
            return Task.CompletedTask;
        };

        _connection.Closed += _ =>
        {
            _connectionState.Status = ConnectionStatus.Disconnected;
            return Task.CompletedTask;
        };
    }

    /// <summary>Ensures the connection is started.</summary>
    public async Task EnsureConnectedAsync(CancellationToken ct = default)
    {
        if (_connection.State == HubConnectionState.Connected)
            return;

        if (_connection.State == HubConnectionState.Disconnected)
        {
            await _connection.StartAsync(ct);
            _connectionState.Status = ConnectionStatus.Connected;
            _logger.LogInformation("SignalR connected to chat hub");
        }
    }

    /// <summary>
    /// Streams a conversation turn, yielding <see cref="RuntimeEventDto"/> as they arrive. Questions for the
    /// person come as <see cref="RuntimeEventDto.ApprovalRequested"/> and wait for <see cref="AnswerAsync"/>.
    /// </summary>
    public async IAsyncEnumerable<RuntimeEventDto> StreamTurnAsync(
        string sessionId,
        string userMessage,
        PermissionMode? permissionMode = null,
        IReadOnlyList<string>? files = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct);

        // Without files, the method every server since Phase 161 has.
        var events = files is { Count: > 0 }
            ? _connection.StreamAsync<RuntimeEventDto>("StreamTurnWithFiles", sessionId, userMessage, permissionMode, files.ToArray(), ct)
            : _connection.StreamAsync<RuntimeEventDto>("StreamTurnWithApprovals", sessionId, userMessage, permissionMode, ct);
        await foreach (var dto in events)
        {
            yield return dto;
        }
    }

    /// <summary>Answers a question the server asked during a turn.</summary>
    public Task AnswerAsync(string questionId, ApprovalAnswer answer, CancellationToken ct = default) =>
        _connection.InvokeAsync("AnswerApproval", questionId, answer, ct);

    /// <summary>Cancels the current turn for a session.</summary>
    public async Task CancelTurnAsync(string sessionId, CancellationToken ct = default)
    {
        await EnsureConnectedAsync(ct);
        await _connection.InvokeAsync("CancelTurn", sessionId, ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    private static ExponentialRetryPolicy BuildRetryPolicy(SignalROptions options)
    {
        return new ExponentialRetryPolicy(options.ReconnectIntervalMs, options.MaxReconnectAttempts);
    }

    private sealed class ExponentialRetryPolicy : IRetryPolicy
    {
        private readonly int _baseMs;
        private readonly int _maxAttempts;

        public ExponentialRetryPolicy(int baseMs, int maxAttempts)
        {
            _baseMs = baseMs;
            _maxAttempts = maxAttempts;
        }

        public TimeSpan? NextRetryDelay(RetryContext retryContext)
        {
            if (retryContext.PreviousRetryCount >= _maxAttempts)
                return null;

            var delay = _baseMs * Math.Pow(1.5, retryContext.PreviousRetryCount);
            return TimeSpan.FromMilliseconds(Math.Min(delay, 60_000));
        }
    }
}
