using System.Collections.Concurrent;

namespace Sovrant.Rendering.Forms;

/// <summary>
/// Half-filled forms, so that going to another page and back loses nothing. Held in memory only, by conversation and
/// form, and cleared when the answers are sent.
/// </summary>
public sealed class FormDrafts
{
    private readonly ConcurrentDictionary<(string Conversation, string Form), Dictionary<string, string>> _drafts = new();

    /// <summary>The values being typed into a form, starting from what the model filled in.</summary>
    public Dictionary<string, string> For(string conversation, string source, ReplyForm form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return _drafts.GetOrAdd((conversation, source), _ => form.Defaults());
    }

    public void Clear(string conversation, string source) => _drafts.TryRemove((conversation, source), out _);
}
