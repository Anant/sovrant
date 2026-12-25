namespace Sovrant.Web.Services;

/// <summary>
/// Owns the CancellationTokenSource for each background turn so navigating
/// away from Chat does not cancel it. Registered as Scoped (one per Blazor
/// circuit / browser tab).
/// </summary>
public sealed class ActiveSessionsService : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ActiveSessionEntry> _sessions = [];

    public event Action? OnChanged;

    // ── Registration ──────────────────────────────────────────────────────────

    /// <summary>
    /// Starts a turn. Each one gets its own entry, so Stop reaches the reply that is running now and coming back
    /// to the chat replays only that reply. The turn passes <paramref name="cts"/> along with what it reports:
    /// a stopped turn that is still winding down is then not mistaken for the one after it.
    /// </summary>
    public void BeginTurn(string sessionId, string? title, CancellationTokenSource cts)
    {
        lock (_lock)
        {
            var name = title ?? (_sessions.TryGetValue(sessionId, out var previous) ? previous.Title : sessionId);
            _sessions[sessionId] = new ActiveSessionEntry(sessionId, name, cts, DateTime.UtcNow);
        }
        OnChanged?.Invoke();
    }

    public bool HasSession(string sessionId)
    {
        lock (_lock) return _sessions.ContainsKey(sessionId);
    }

    public int RunningCount()
    {
        lock (_lock) return _sessions.Values.Count(s => s.Status == ActiveSessionStatus.Running);
    }

    // ── Live attachment ───────────────────────────────────────────────────────

    /// <summary>
    /// Attaches the Chat component as a live listener. Replays buffered events
    /// immediately, then subscribes to new events going forward.
    /// Returns (buffered, isRunning) so the component can seed its UI.
    /// </summary>
    public (IReadOnlyList<object> Buffered, bool IsRunning) Attach(string sessionId, Action<object> handler)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var entry))
                return ([], false);
            entry.LiveHandler = handler;
            return (entry.Buffer.ToList(), entry.Status == ActiveSessionStatus.Running);
        }
    }

    /// <summary>True while this conversation's reply is still running (not finished, failed or cancelled).</summary>
    public bool IsRunning(string sessionId)
    {
        lock (_lock)
            return _sessions.TryGetValue(sessionId, out var entry) && entry.Status == ActiveSessionStatus.Running;
    }

    /// <summary>Removes the live handler without cancelling. Called on Chat dispose.</summary>
    public void Detach(string sessionId)
    {
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out var entry))
                entry.LiveHandler = null;
        }
    }

    // ── Event pipeline ────────────────────────────────────────────────────────

    /// <summary>Buffers the event and forwards it to the live handler if one is attached.</summary>
    public void PushEvent(string sessionId, object evt, CancellationTokenSource? turn = null)
    {
        Action<object>? handler;
        lock (_lock)
        {
            if (Find(sessionId, turn) is not { } entry) return;
            // Merges text chunks so a long reply replays in full (it used to stop at 500 events).
            Sovrant.Runtime.Conversation.RuntimeEventBuffer.Add(entry.Buffer, evt);
            handler = entry.LiveHandler;
        }
        handler?.Invoke(evt);
    }

    public void Complete(string sessionId, CancellationTokenSource? turn = null)
    {
        lock (_lock)
        {
            if (Find(sessionId, turn) is { } entry)
            {
                entry.Status = ActiveSessionStatus.Completed;
                entry.EndedAt = DateTime.UtcNow;
                ScheduleAutoCleanup(entry);
            }
        }
        OnChanged?.Invoke();
    }

    public void Fail(string sessionId, string error, CancellationTokenSource? turn = null)
    {
        lock (_lock)
        {
            if (Find(sessionId, turn) is { } entry)
            {
                entry.Status = ActiveSessionStatus.Failed;
                entry.Error = error;
                entry.EndedAt = DateTime.UtcNow;
                ScheduleAutoCleanup(entry);
            }
        }
        OnChanged?.Invoke();
    }

    public void Cancel(string sessionId)
    {
        CancellationTokenSource? cts;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out var entry)) return;
            cts = entry.Cts;
            entry.Status = ActiveSessionStatus.Failed;
            entry.Error = "Cancelled";
            entry.EndedAt = DateTime.UtcNow;
            ScheduleAutoCleanup(entry);
        }
        try { cts?.Cancel(); } catch { /* already disposed */ }
        OnChanged?.Invoke();
    }

    /// <summary>Removes a completed/failed session from the list (user dismissed it).</summary>
    public void Dismiss(string sessionId)
    {
        lock (_lock) _sessions.Remove(sessionId);
        OnChanged?.Invoke();
    }

    public IReadOnlyList<ActiveSessionInfo> GetAll()
    {
        lock (_lock)
            return _sessions.Values
                .Select(e => new ActiveSessionInfo(e.SessionId, e.Title, e.Status, e.StartedAt, e.EndedAt, e.Error))
                .ToList();
    }

    /// <summary>The chat's entry, unless <paramref name="turn"/> names a turn that a newer one has replaced. Call under the lock.</summary>
    private ActiveSessionEntry? Find(string sessionId, CancellationTokenSource? turn) =>
        _sessions.TryGetValue(sessionId, out var entry) && (turn is null || ReferenceEquals(entry.Cts, turn)) ? entry : null;

    // ── Cleanup ───────────────────────────────────────────────────────────────

    private void ScheduleAutoCleanup(ActiveSessionEntry entry)
    {
        // called inside lock — fire-and-forget cleanup after 30 min
        _ = Task.Delay(TimeSpan.FromMinutes(30)).ContinueWith(_ =>
        {
            lock (_lock)
            {
                // Only what was finished then: the chat may have a newer reply by now.
                if (_sessions.TryGetValue(entry.SessionId, out var current) && ReferenceEquals(current, entry))
                    _sessions.Remove(entry.SessionId);
            }
            OnChanged?.Invoke();
        }, TaskScheduler.Default);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var e in _sessions.Values.Where(e => e.Status == ActiveSessionStatus.Running))
            {
                try { e.Cts?.Cancel(); } catch (Exception ex) when (ex is ObjectDisposedException or AggregateException) { /* already finished */ }
            }
            _sessions.Clear();
        }
    }

    // ── Inner types ───────────────────────────────────────────────────────────

    private sealed class ActiveSessionEntry(string sessionId, string title, CancellationTokenSource cts, DateTime startedAt)
    {
        public string SessionId { get; } = sessionId;
        public string Title { get; } = title;
        public CancellationTokenSource? Cts { get; } = cts;
        public DateTime StartedAt { get; } = startedAt;
        public DateTime? EndedAt { get; set; }
        public ActiveSessionStatus Status { get; set; } = ActiveSessionStatus.Running;
        public string? Error { get; set; }
        public Action<object>? LiveHandler { get; set; }
        public List<object> Buffer { get; } = [];
    }
}

public enum ActiveSessionStatus { Running, Completed, Failed }

public sealed record ActiveSessionInfo(
    string SessionId,
    string Title,
    ActiveSessionStatus Status,
    DateTime StartedAt,
    DateTime? EndedAt,
    string? Error)
{
    public TimeSpan Elapsed => (EndedAt ?? DateTime.UtcNow) - StartedAt;
}
