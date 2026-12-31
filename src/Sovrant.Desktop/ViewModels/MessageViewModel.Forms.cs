using CommunityToolkit.Mvvm.ComponentModel;
using Sovrant.Rendering.Forms;

namespace Sovrant.Desktop.ViewModels;

/// <summary>What a form in a reply needs from the chat it is in (Phase 150).</summary>
public interface IFormChat
{
    FormDrafts Drafts { get; }

    string SessionId { get; }

    /// <summary>Sends a form's answers as the person's message.</summary>
    Task SendFormAsync(string answers);

    /// <summary>Sends other answers as a new version of the message that held the first ones.</summary>
    Task ChangeFormAsync(MessageViewModel answer, string answers);

    void FocusMessageBox();

    Task ShowVersionAsync(string? entryId);
}

public partial class MessageViewModel
{
    /// <summary>The next message the person sent after this reply: a form in it may have been answered there.</summary>
    [ObservableProperty]
    private MessageViewModel? _answer;

    /// <summary>False while a reply is being written.</summary>
    [ObservableProperty]
    private bool _canAnswer = true;

    /// <summary>True for a message whose words a form's card already shows, so it is not shown a second time.</summary>
    [ObservableProperty]
    private bool _isShownInForm;

    /// <summary>The chat this reply is in; null where there is none, so a form is shown as its text.</summary>
    public IFormChat? FormChat { get; set; }
}
