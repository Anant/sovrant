using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Session;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Phase 152 — the versions of a message, and what editing or regenerating it needs on screen.</summary>
public partial class MessageViewModel
{
    /// <summary>The saved entry of a message the person sent. Null until saved.</summary>
    [ObservableProperty]
    private string? _entryId;

    /// <summary>The versions of a message the person sent, when there is more than one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessageVersions), nameof(HasReplyVersions), nameof(VersionText), nameof(HasPrevious), nameof(HasNext))]
    private MessageVersion? _version;

    /// <summary>What the reply to this message changed, which a new version does not undo.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RegenerateNote))]
    private string? _replyChanged;

    /// <summary>What happened after this message that editing it does not undo.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditWarning))]
    private string? _laterChanged;

    /// <summary>The message this reply answers.</summary>
    [ObservableProperty]
    private MessageViewModel? _question;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _draft = string.Empty;

    [ObservableProperty]
    private bool _isChoosingModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoChoices))]
    private bool _choicesLoaded;

    public ObservableCollection<ModelPick> Choices { get; } = [];

    public bool HasNoChoices => ChoicesLoaded && Choices.Count == 0;

    public static string NoChoicesText => App.IsConnectedToServer ? "The server picks the model." : "No other model is set up.";

    /// <summary>The words differ between the versions, so the switcher belongs under the message.</summary>
    public bool HasMessageVersions => Version is { SameText: false };

    /// <summary>The words are the same and the replies differ, so the switcher belongs under the reply.</summary>
    public bool HasReplyVersions => Version is { SameText: true };

    public string VersionText => Version is { } v ? $"{v.Index} of {v.Count}" : string.Empty;

    public bool HasPrevious => Version?.PreviousId is not null;

    public bool HasNext => Version?.NextId is not null;

    public string RegenerateNote => ReplyChanged is { } changed
        ? $"The first reply is kept. {changed} Those changes stay, and Sovrant asks again before changing more."
        : "The first reply is kept.";

    public string? EditWarning => LaterChanged is { } later ? $"{later} Editing your message does not undo that." : null;
}
