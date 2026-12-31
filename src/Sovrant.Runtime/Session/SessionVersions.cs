namespace Sovrant.Runtime.Session;

/// <summary>
/// The versions of one message on screen: every message the person sent at that point of the conversation, oldest first.
/// </summary>
/// <param name="EntryId">The message on screen.</param>
/// <param name="Index">Its place among the versions, from 1.</param>
/// <param name="Count">How many versions there are.</param>
/// <param name="PreviousId">The version before it, or null.</param>
/// <param name="NextId">The version after it, or null.</param>
/// <param name="SameText">All versions say the same thing, so what differs is the reply ("Try again").</param>
public sealed record MessageVersion(string EntryId, int Index, int Count, string? PreviousId, string? NextId, bool SameText);

/// <summary>What a conversation on screen has in the way of versions.</summary>
/// <param name="Messages">The messages on screen that have more than one version.</param>
/// <param name="UnfinishedEntryId">
/// Set when a new version was started and nothing was written for it (the app closed in between): showing this entry
/// brings the earlier one back.
/// </param>
public sealed record SessionVersionState(IReadOnlyList<MessageVersion> Messages, string? UnfinishedEntryId = null)
{
    /// <summary>A conversation with no versions.</summary>
    public static SessionVersionState None { get; } = new([]);
}

/// <summary>A saved entry as far as versions care: what it follows, and where it came in the order of saving.</summary>
/// <param name="Id">The entry id.</param>
/// <param name="ParentId">The entry it follows, or empty for the first one.</param>
/// <param name="Role">Its role.</param>
/// <param name="Content">Its text.</param>
public sealed record VersionNode(string Id, string ParentId, string Role, string Content);

/// <summary>
/// The tree a conversation with versions makes. Nothing is ever overwritten: a new version is a second entry following the
/// same one, and the "head" says which line through the tree is on screen. Shared by the database providers.
/// </summary>
public sealed class SessionVersions
{
    private readonly Dictionary<string, (VersionNode Node, int Order)> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _children = new(StringComparer.Ordinal);

    /// <summary>Builds the tree from entries in the order they were saved.</summary>
    public SessionVersions(IEnumerable<VersionNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        foreach (var node in nodes)
        {
            _nodes[node.Id] = (node, _nodes.Count);
            if (!_children.TryGetValue(node.ParentId, out var list))
                _children[node.ParentId] = list = [];
            list.Add(node.Id);
        }
    }

    /// <summary>The ids from the first entry down to <paramref name="head"/>: the conversation on screen.</summary>
    public IReadOnlyList<string> Path(string head)
    {
        var path = new List<string>();
        var id = head;
        // The count bound ends the walk should saved links ever form a loop.
        while (path.Count < _nodes.Count && _nodes.TryGetValue(id, out var entry))
        {
            path.Add(id);
            id = entry.Node.ParentId;
        }

        path.Reverse();
        return path;
    }

    /// <summary>The newest entry that follows <paramref name="id"/>, directly or not; itself when nothing does.</summary>
    public string? Latest(string id)
    {
        if (!_nodes.TryGetValue(id, out var start)) return null;
        var best = (Id: id, start.Order);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var open = new Stack<string>([id]);
        while (open.TryPop(out var next))
        {
            if (!seen.Add(next)) continue;
            if (_nodes[next].Order > best.Order) best = (next, _nodes[next].Order);
            if (_children.TryGetValue(next, out var children))
                foreach (var child in children) open.Push(child);
        }

        return best.Id;
    }

    /// <summary>What the entry follows, or null when the entry is unknown.</summary>
    public string? ParentOf(string id) => _nodes.TryGetValue(id, out var entry) ? entry.Node.ParentId : null;

    /// <summary>The versions of the messages on screen when <paramref name="head"/> is the last entry shown.</summary>
    public SessionVersionState State(string head)
    {
        ArgumentNullException.ThrowIfNull(head);

        // The messages a person sent, grouped by the point of the conversation they were sent at. A summary saved in
        // between (compaction) is not a point of its own.
        var sentAt = _nodes.Values
            .Where(e => e.Node.Role == "user")
            .OrderBy(e => e.Order)
            .GroupBy(e => PointBefore(e.Node), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Node).ToList(), StringComparer.Ordinal);

        var messages = new List<MessageVersion>();
        foreach (var id in Path(head))
        {
            var node = _nodes[id].Node;
            if (node.Role != "user") continue;
            var versions = sentAt[PointBefore(node)];
            if (versions.Count < 2) continue;
            var at = versions.FindIndex(v => v.Id == id);
            messages.Add(new MessageVersion(id, at + 1, versions.Count,
                at > 0 ? versions[at - 1].Id : null,
                at < versions.Count - 1 ? versions[at + 1].Id : null,
                versions.All(v => string.Equals(v.Content, node.Content, StringComparison.Ordinal))));
        }

        // The head is normally the newest entry of its line. When something follows it, a version was started and never written.
        var latest = head.Length == 0
            ? _children.GetValueOrDefault(head) is { Count: > 0 } roots ? Latest(roots[^1]) : null
            : _children.ContainsKey(head) ? Latest(head) : null;
        return new SessionVersionState(messages, latest);
    }

    private string PointBefore(VersionNode node)
    {
        var parent = node.ParentId;
        for (var steps = 0; steps < _nodes.Count && _nodes.TryGetValue(parent, out var entry)
             && entry.Node.Role == Conversation.ConversationCompaction.EntryRole; steps++)
        {
            parent = entry.Node.ParentId;
        }

        return parent;
    }
}
