using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

using Sovrant.Api.Ui;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Desktop mirror of the Web ActiveSessionsService. Singleton — survives
/// navigation so background turns keep running after the user leaves Chat.
/// </summary>
public sealed partial class ActiveSessionsViewModel : ObservableObject, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, ActiveSessionEntry> _sessions = [];

    public ObservableCollection<ActiveSessionInfoViewModel> ActiveSessions { get; } = [];

    public bool HasActiveSessions => ActiveSessions.Count > 0;

    public ActiveSessionsViewModel()
    {
        ActiveSessions.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasActiveSessions));
    }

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
        RefreshObservable();
    }

    public bool HasSession(string sessionId)
    {
        lock (_lock) return _sessions.ContainsKey(sessionId);
    }

    /// <summary>True while this conversation's reply is still running (not finished, failed or cancelled).</summary>
    public bool IsRunning(string sessionId)
    {
        lock (_lock)
            return _sessions.TryGetValue(sessionId, out var entry) && entry.Status == ActiveSessionStatus.Running;
    }

    public int RunningCount()
    {
        lock (_lock) return _sessions.Values.Count(s => s.Status == ActiveSessionStatus.Running);
    }

    // ── Live attachment ───────────────────────────────────────────────────────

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

    public void Detach(string sessionId)
    {
        lock (_lock)
        {
            if (_sessions.TryGetValue(sessionId, out var entry))
                entry.LiveHandler = null;
        }
    }

    // ── Event pipeline ────────────────────────────────────────────────────────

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
        RefreshObservable();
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
        RefreshObservable();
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
        try { cts?.Cancel(); } catch (Exception ex) when (ex is ObjectDisposedException or AggregateException) { /* already finished */ }
        RefreshObservable();
    }

    public void Dismiss(string sessionId)
    {
        lock (_lock) _sessions.Remove(sessionId);
        RefreshObservable();
    }

    public IReadOnlyList<ActiveSessionInfo> GetAll()
    {
        lock (_lock)
            return _sessions.Values
                .Select(e => new ActiveSessionInfo(e.SessionId, e.Title, e.Status, e.StartedAt, e.EndedAt, e.Error))
                .ToList();
    }

    // ── Observable sync ───────────────────────────────────────────────────────

    private void RefreshObservable()
    {
        Dispatcher.UIThread.Post(() =>
        {
            List<ActiveSessionInfo> snapshot;
            lock (_lock)
                snapshot = _sessions.Values
                    .Select(e => new ActiveSessionInfo(e.SessionId, e.Title, e.Status, e.StartedAt, e.EndedAt, e.Error))
                    .ToList();

            // Remove stale
            for (int i = ActiveSessions.Count - 1; i >= 0; i--)
            {
                var vm = ActiveSessions[i];
                if (!snapshot.Any(s => s.SessionId == vm.SessionId))
                    ActiveSessions.RemoveAt(i);
            }

            // Add new / update existing
            foreach (var info in snapshot)
            {
                var existing = ActiveSessions.FirstOrDefault(v => v.SessionId == info.SessionId);
                if (existing is null)
                    ActiveSessions.Add(new ActiveSessionInfoViewModel(info, this));
                else
                    existing.Update(info);
            }
        });
    }

    /// <summary>The chat's entry, unless <paramref name="turn"/> names a turn that a newer one has replaced. Call under the lock.</summary>
    private ActiveSessionEntry? Find(string sessionId, CancellationTokenSource? turn) =>
        _sessions.TryGetValue(sessionId, out var entry) && (turn is null || ReferenceEquals(entry.Cts, turn)) ? entry : null;

    // ── Cleanup ───────────────────────────────────────────────────────────────

    private void ScheduleAutoCleanup(ActiveSessionEntry entry)
    {
        _ = Task.Delay(TimeSpan.FromMinutes(30)).ContinueWith(_ =>
        {
            lock (_lock)
            {
                // Only what was finished then: the chat may have a newer reply by now.
                if (_sessions.TryGetValue(entry.SessionId, out var current) && ReferenceEquals(current, entry))
                    _sessions.Remove(entry.SessionId);
            }
            RefreshObservable();
        }, TaskScheduler.Default);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var e in _sessions.Values.Where(e => e.Status == ActiveSessionStatus.Running))
                try { e.Cts?.Cancel(); } catch (Exception ex) when (ex is ObjectDisposedException or AggregateException) { /* already finished */ }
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

public partial class ActiveSessionInfoViewModel : ObservableObject
{
    private readonly ActiveSessionsViewModel _owner;

    public string SessionId { get; }

    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private ActiveSessionStatus _status;
    [ObservableProperty] private DateTime _startedAt;
    [ObservableProperty] private DateTime? _endedAt;
    [ObservableProperty] private string? _error;

    public bool IsRunning => Status == ActiveSessionStatus.Running;
    public string StatusIcon => Status switch
    {
        ActiveSessionStatus.Running => IconNames.Refresh,
        ActiveSessionStatus.Completed => IconNames.Done,
        ActiveSessionStatus.Failed => IconNames.Failed,
        _ => "",
    };
    public TimeSpan Elapsed => (EndedAt ?? DateTime.UtcNow) - StartedAt;
    public string ElapsedDisplay => Elapsed.TotalSeconds < 60
        ? $"{(int)Elapsed.TotalSeconds}s"
        : $"{(int)Elapsed.TotalMinutes}m {Elapsed.Seconds}s";

    public ActiveSessionInfoViewModel(ActiveSessionInfo info, ActiveSessionsViewModel owner)
    {
        _owner = owner;
        SessionId = info.SessionId;
        Update(info);
    }

    public void Update(ActiveSessionInfo info)
    {
        Title = info.Title;
        Status = info.Status;
        StartedAt = info.StartedAt;
        EndedAt = info.EndedAt;
        Error = info.Error;
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StatusIcon));
        OnPropertyChanged(nameof(Elapsed));
        OnPropertyChanged(nameof(ElapsedDisplay));
    }

    public void Cancel() => _owner.Cancel(SessionId);
    public void Dismiss() => _owner.Dismiss(SessionId);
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
