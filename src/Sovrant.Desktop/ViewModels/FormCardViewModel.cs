using System.ComponentModel;
using Sovrant.Rendering.Forms;

namespace Sovrant.Desktop.ViewModels;

/// <summary>A form in a reply (Phase 150): what is typed into it, and where it stands.</summary>
public sealed class FormCardViewModel(string source, ReplyForm form, MessageViewModel reply) : ViewModelBase
{
    private Dictionary<string, string>? _changed;
    private readonly HashSet<string> _touched = new(StringComparer.Ordinal);
    private bool _tried;

    public ReplyForm Form { get; } = form;

    public MessageViewModel Reply { get; } = reply;

    /// <summary>Raised when the card has to be drawn again.</summary>
    public event Action? Redraw;

    public FormState State => Form.State(Reply.IsStreaming, Reply.Answer?.Text);

    public bool IsChanging => _changed is not null;

    public bool CanSend => Reply.CanAnswer && State != FormState.Arriving;

    /// <summary>The answers that were sent, by field name.</summary>
    public IReadOnlyDictionary<string, string>? Sent => Form.Answers(Reply.Answer?.Text);

    private Dictionary<string, string> Values =>
        _changed ?? (Reply.FormChat is { } chat ? chat.Drafts.For(chat.SessionId, source, Form) : Form.Defaults());

    public string Value(FormField field) => Values.GetValueOrDefault(field.Name) ?? string.Empty;

    public void Set(FormField field, string value)
    {
        ArgumentNullException.ThrowIfNull(field);
        Values[field.Name] = value;
        _touched.Add(field.Name);
    }

    /// <summary>What to say under a field; null until the person has typed in it or tried to send.</summary>
    public string? Problem(FormField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return State != FormState.Passed && (_tried || _touched.Contains(field.Name)) ? ReplyForm.Check(field, Value(field)) : null;
    }

    public void Change()
    {
        _changed = new Dictionary<string, string>(Sent ?? Form.Defaults(), StringComparer.Ordinal);
        _touched.Clear();
        _tried = false;
        Redraw?.Invoke();
    }

    public void Cancel()
    {
        _changed = null;
        Redraw?.Invoke();
    }

    public async Task SendAsync()
    {
        var values = Values;
        _tried = true;
        if (!CanSend || Reply.FormChat is not { } chat || !Form.CanSend(values))
        {
            Redraw?.Invoke();
            return;
        }

        var text = Form.Message(values);
        if (_changed is not null && Reply.Answer is { } answer)
        {
            _changed = null;
            await chat.ChangeFormAsync(answer, text);
            return;
        }
        chat.Drafts.Clear(chat.SessionId, source);
        await chat.SendFormAsync(text);
    }

    private MessageViewModel? _watched;

    public void Watch()
    {
        Reply.PropertyChanged += OnReplyChanged;
        WatchAnswer();
    }

    public void Unwatch()
    {
        Reply.PropertyChanged -= OnReplyChanged;
        if (_watched is not null) _watched.PropertyChanged -= OnAnswerChanged;
        _watched = null;
    }

    // The answer's versions are read after it appears.
    private void WatchAnswer()
    {
        if (_watched == Reply.Answer) return;
        if (_watched is not null) _watched.PropertyChanged -= OnAnswerChanged;
        _watched = Reply.Answer;
        if (_watched is not null) _watched.PropertyChanged += OnAnswerChanged;
    }

    private void OnReplyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MessageViewModel.Answer) or nameof(MessageViewModel.CanAnswer) or nameof(MessageViewModel.IsStreaming)))
            return;
        WatchAnswer();
        Redraw?.Invoke();
    }

    private void OnAnswerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageViewModel.Version)) Redraw?.Invoke();
    }
}
