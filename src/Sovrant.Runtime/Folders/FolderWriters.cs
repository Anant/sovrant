using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Folders;

/// <summary>
/// One conversation at a time changes files in a folder on a shared server (Phase 167). A folder is held from
/// a reply's first change until that reply ends.
/// </summary>
internal sealed class FolderWriters
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _replies = new(StringComparer.Ordinal);
    private readonly List<(string SessionId, string Folder)> _held = [];

    /// <summary>Marks a reply as running; disposing the result lets its folders go. Sub-agents nest.</summary>
    internal IDisposable BeginReply(string sessionId)
    {
        lock (_gate)
            _replies[sessionId] = _replies.GetValueOrDefault(sessionId) + 1;
        return new Reply(this, sessionId);
    }

    /// <summary>False when another conversation's reply is changing this folder, or one around or inside it.</summary>
    internal bool TryHold(string sessionId, string folder)
    {
        lock (_gate)
        {
            if (_held.Exists(h => h.SessionId != sessionId && Overlap(h.Folder, folder)))
                return false;
            // Outside a reply nothing would ever let go again, so nothing is held.
            if (_replies.ContainsKey(sessionId) && !_held.Contains((sessionId, folder)))
                _held.Add((sessionId, folder));
            return true;
        }
    }

    private static bool Overlap(string a, string b)
    {
        var first = FolderPath.Normalize(a) ?? a;
        var second = FolderPath.Normalize(b) ?? b;
        return new FolderLocation(a).Contains(second) || new FolderLocation(b).Contains(first);
    }

    private void End(string sessionId)
    {
        lock (_gate)
        {
            var left = _replies.GetValueOrDefault(sessionId) - 1;
            if (left > 0)
            {
                _replies[sessionId] = left;
                return;
            }

            _replies.Remove(sessionId);
            _held.RemoveAll(h => h.SessionId == sessionId);
        }
    }

    private sealed class Reply(FolderWriters writers, string sessionId) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            if (_ended) return;
            _ended = true;
            writers.End(sessionId);
        }
    }
}
