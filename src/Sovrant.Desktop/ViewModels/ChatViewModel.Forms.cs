using System.Collections.Specialized;
using Sovrant.Rendering.Forms;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Phase 150 — forms in replies.</summary>
public partial class ChatViewModel : IFormChat
{
    /// <summary>Shared by every chat view, because moving to another page replaces this one.</summary>
    public FormDrafts Drafts { get; }

    /// <summary>Raised when a person chooses to answer a form in their own words.</summary>
    public event Action? MessageBoxWanted;

    public void FocusMessageBox() => MessageBoxWanted?.Invoke();

    public async Task SendFormAsync(string answers)
    {
        if (!IsSending && !string.IsNullOrWhiteSpace(answers))
            await SendToRuntimeAsync(answers, CancellationToken.None);
    }

    public Task ChangeFormAsync(MessageViewModel answer, string answers) => StartVersionAsync(answer, answers, model: null);

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => LinkForms();

    // Each reply is told which message followed it, which is where a form in it would have been answered.
    private void LinkForms()
    {
        MessageViewModel? next = null;
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            var message = Messages[i];
            if (message.IsUser)
            {
                message.IsShownInForm = i > 0 && !Messages[i - 1].IsUser
                    && FormReader.IsAnswerTo(Messages[i - 1].ShownText, message.Text);
                next = message;
                continue;
            }
            message.FormChat = this;
            message.CanAnswer = !IsSending;
            message.Answer = next;
        }
    }
}
