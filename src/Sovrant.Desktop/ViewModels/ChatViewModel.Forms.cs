using System.Collections.Specialized;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Rendering.FollowUps;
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

    [RelayCommand]
    private Task CheckAgainAsync() => SendFormAsync(Sovrant.Runtime.Checks.CodeCheckRequests.CheckAgain);

    [RelayCommand]
    private Task ContinueReplyAsync() => SendFormAsync(Sovrant.Runtime.Checks.CodeCheckRequests.Continue);

    private static readonly Dictionary<string, Sovrant.Runtime.Tools.ToolGroupMode> NoToolChoices = [];

    // Kept with the chat at once; a chat that isn't saved yet gets them with its first message.
    private void OnToolGroupsChosen() => _ = Sovrant.Runtime.Tools.ToolGroupState.SaveChoicesAsync(
        _sessionStore, SessionId, App.SovrantUserId, _activeContext.ToolGroupModes);

    [RelayCommand]
    private Task TurnOnToolsAsync(MessageViewModel reply)
    {
        if (IsSending || reply.ToolGroupNeededId is not { } id) return Task.CompletedTask;
        _activeContext.TurnOnToolGroup(id);
        return SendFormAsync($"{reply.ToolGroupNeededName} is on now. Please carry on.");
    }

    [RelayCommand]
    private Task AnswerWithoutToolsAsync(MessageViewModel reply) =>
        SendFormAsync($"Answer without the {reply.ToolGroupNeededName} tools.");

    // Only fills the box: the person reads it and sends it, or not.
    [RelayCommand]
    private void UseFollowUp(string suggestion)
    {
        InputText = string.IsNullOrWhiteSpace(InputText) ? suggestion : $"{InputText.TrimEnd()} {suggestion}";
        FocusMessageBox();
    }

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
                message.FollowUps = [];
                message.IsShownInForm = i > 0 && !Messages[i - 1].IsUser
                    && FormReader.IsAnswerTo(Messages[i - 1].ShownText, message.Text);
                next = message;
                continue;
            }
            message.FollowUps = i == Messages.Count - 1 && !IsSending && !message.HasError
                ? FollowUpReader.In(message.ShownText)
                : [];
            message.CanAskAgain = i == Messages.Count - 1 && !IsSending;
            message.FormChat = this;
            message.CanAnswer = !IsSending;
            message.Answer = next;
        }
    }
}
