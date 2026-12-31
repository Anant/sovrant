using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Folders;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Types or picks one folder on disk. A refused one says why and offers a safe folder in Documents.</summary>
/// <param name="placeholder">The example in the empty box.</param>
/// <param name="buttonText">What the button says.</param>
/// <param name="use">Uses the folder; returns why it was refused, or null.</param>
/// <param name="suggest">A safe folder to offer after a refusal.</param>
public sealed partial class FolderEntryViewModel(string placeholder, string buttonText, Func<string, Task<string?>> use, Func<Task<string?>> suggest) : ViewModelBase
{
    public string Placeholder => placeholder;
    public string ButtonText => buttonText;

    [ObservableProperty]
    private string _folder = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem), nameof(ProblemText))]
    private string? _problem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSuggestion), nameof(ProblemText))]
    private string? _suggestion;

    public bool HasProblem => Problem is not null;
    public bool HasSuggestion => Suggestion is not null;
    public string ProblemText => Suggestion is null ? Problem ?? string.Empty : $"{Problem} Try {Suggestion} instead.";

    [RelayCommand]
    private Task Add() => string.IsNullOrWhiteSpace(Folder) ? Task.CompletedTask : UseAsync(Folder.Trim());

    [RelayCommand]
    private Task UseSuggestion() => Suggestion is { } folder ? UseAsync(folder) : Task.CompletedTask;

    internal async Task UseAsync(string folder)
    {
        var problem = await use(folder);
        Suggestion = problem is null ? null : await suggest();
        Problem = problem;
        Folder = problem is null ? string.Empty : folder;
    }
}

/// <summary>One folder on disk in a list.</summary>
public sealed record FolderRowViewModel(string Path, string? Source, bool IsSaveHere, bool CanBeSaveHere, bool CanRemove)
{
    public bool HasSource => Source is not null;
}

/// <summary>
/// The folders on disk of a project, of the person, or of one chat (Phase 161). The same rows, buttons and
/// refusals everywhere; only where they are kept differs.
/// </summary>
public sealed partial class FolderListViewModel : ViewModelBase, IDisposable
{
    private readonly IFolderService _service;
    private readonly FolderOwner _owner;
    private readonly string _ownerId;
    private readonly Func<string>? _sessionId;
    private readonly bool _canEdit;
    private ChatFolders? _folders;

    private FolderListViewModel(IFolderService service, FolderOwner owner, string ownerId, bool canEdit, string? projectName, Func<string>? sessionId)
    {
        _service = service;
        _owner = owner;
        _ownerId = ownerId;
        // On a server only an admin changes folders, in Governance (Phase 167).
        _canEdit = canEdit && !service.ServerManaged;
        _sessionId = sessionId;
        Entry = new(sessionId is null ? (App.IsConnectedToServer ? "Add a folder on the server, for example /srv/projects/site" : @"Add a folder, for example C:\Projects\site or /home/me/site") : "Add a folder for this chat",
            "Add", AddAsync, () => service.SuggestAsync(projectName));
        if (sessionId is not null)
            service.Changed += OnFoldersChanged;
    }

    /// <summary>A project's <b>Folders on disk</b>.</summary>
    public static FolderListViewModel? ForProject(string projectId, string projectName, bool canEdit) =>
        Service is { } service ? new(service, FolderOwner.Project, projectId, canEdit, projectName, null) : null;

    /// <summary>The person's own <b>Folders Sovrant may use</b>.</summary>
    public static FolderListViewModel? ForPerson() =>
        Service is { } service ? new(service, FolderOwner.Person, App.SovrantUserId, canEdit: true, null, null) : null;

    /// <summary>What applies in one chat, for the header's <b>Folders</b> chip.</summary>
    public static FolderListViewModel? ForChat(Func<string> sessionId) =>
        Service is { } service ? new(service, FolderOwner.Person, App.SovrantUserId, canEdit: true, null, sessionId) : null;

    internal static FolderListViewModel ForTest(IFolderService service, FolderOwner owner, string ownerId, bool canEdit = true, Func<string>? sessionId = null) =>
        new(service, owner, ownerId, canEdit, null, sessionId);

    private static IFolderService? Service => App.Services?.GetService(typeof(IFolderService)) as IFolderService;

    public ObservableCollection<FolderRowViewModel> Rows { get; } = [];
    public FolderEntryViewModel Entry { get; }
    public bool IsChat => _sessionId is not null;
    public string PersonTitle => _service.ServerManaged ? "Code folders" : "Folders Sovrant may use";
    public string ProjectTitle => _service.ServerManaged ? "Code folders" : "Folders on disk";
    public string ChatTitle => _service.ServerManaged ? "Code folders for this chat" : "Folders on disk Sovrant may use in this chat";
    public bool CanAdd => _canEdit;
    public static string Note => FolderWording.NotSovrantFolders(onServer: App.IsConnectedToServer);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _notice = string.Empty;

    [ObservableProperty]
    private string _intro = string.Empty;

    [ObservableProperty]
    private string _chipText = string.Empty;

    [ObservableProperty]
    private bool _asksForAll;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveHere))]
    private string? _saveHere;

    public bool HasSaveHere => SaveHere is not null;
    public bool HasNotice => Notice.Length > 0;
    public bool ShowSaveHint => !IsChat && HasSaveHere;

    [RelayCommand]
    internal async Task LoadAsync()
    {
        _folders = _sessionId is null
            ? await _service.GetAsync(_owner, _ownerId)
            : await _service.GetForChatAsync(App.SovrantUserId, _sessionId());
        var canChoose = _service.ServerManaged ? false : _sessionId is null
            ? _canEdit
            : await _service.CanEditAsync(_folders.Owner, _folders.ProjectId ?? App.SovrantUserId, App.SovrantUserId);
        Show(_folders, canChoose, await _service.DescribeAdminLimitAsync());
    }

    private void Show(ChatFolders folders, bool canChooseSaveHere, string? limit)
    {
        var managed = _service.ServerManaged;
        var source = !IsChat ? null : managed ? "Set by your admin" : folders.Owner == FolderOwner.Project ? "From the project" : "From your Settings";
        Rows.Clear();
        foreach (var folder in folders.Listed)
            Rows.Add(new(folder, source, folder == folders.SaveHere, canChooseSaveHere && folder != folders.SaveHere, !IsChat && _canEdit));
        foreach (var folder in folders.AddedForChat)
            Rows.Add(new(folder, "Added for this chat", folder == folders.SaveHere, false, true));

        SaveHere = folders.SaveHere;
        ChipText = FolderWording.Chip(folders, managed);
        AsksForAll = !managed && folders.AsksFirst && folders.All.Count == 0;
        Intro = string.Join(' ', new[] { IsChat ? null : IntroText, limit }.Where(t => t is not null));
        Notice = IsChat ? (folders.SaveHere is null ? FolderWording.NoSaveFolder(folders) : string.Empty)
            : folders.Listed.Count > 0 ? string.Empty
            : folders.AsksFirst ? "No folders set. Sovrant asks before using any folder, and where to save the first new file."
            : "No folders set. Sovrant may use any folder except the ones the system needs. Add one, and it asks before using any other.";
        if (managed)
        {
            Intro = IsChat ? string.Empty : "Folders on the server are set by your admin.";
            Notice = folders.All.Count == 0 ? "Documents and code are kept with your task files."
                : folders.SaveHere is null ? "New files are kept with your task files." : string.Empty;
        }

        OnPropertyChanged(nameof(ShowSaveHint));
    }

    private string IntroText => _owner == FolderOwner.Project
        ? $"Chats in this project can only use these folders on the {(App.IsConnectedToServer ? "server" : "computer")}." + (_canEdit ? string.Empty : " Only the project's Lead can change them.")
        : $"You choose where Sovrant may work on {(App.IsConnectedToServer ? "the server" : "this computer")}. This list is for chats that are not in a project; a project has its own under its Settings.";

    private async Task<string?> AddAsync(string folder)
    {
        var problem = _sessionId is null
            ? await _service.AddAsync(_owner, _ownerId, folder)
            : await _service.AddForChatAsync(App.SovrantUserId, _sessionId(), folder);
        await LoadAsync();
        return problem;
    }

    [RelayCommand]
    private async Task RemoveAsync(FolderRowViewModel row)
    {
        if (_sessionId is null) await _service.RemoveAsync(_owner, _ownerId, row.Path);
        else await _service.RemoveForChatAsync(App.SovrantUserId, _sessionId(), row.Path);
        await LoadAsync();
    }

    [RelayCommand]
    private async Task SaveInAsync(FolderRowViewModel row)
    {
        await _service.SetSaveHereAsync(_folders?.Owner ?? _owner, _folders?.ProjectId ?? _ownerId, row.Path);
        await LoadAsync();
    }

    private void OnFoldersChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => LoadCommand.Execute(null));

    public void Dispose() => _service.Changed -= OnFoldersChanged;
}

/// <summary>The card that asks whether a tool may use a folder, or where to save the first new file.</summary>
public sealed partial class FolderQuestionViewModel : ViewModelBase
{
    private readonly FolderRequest _request;
    private readonly IFolderService _service;
    private readonly Action<FolderAnswer> _answer;

    public FolderQuestionViewModel(FolderRequest request, IFolderService service, Action<FolderAnswer> answer)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(service);
        _request = request;
        _service = service;
        _answer = answer;
        Entry = new("Full path of the folder", "Save here", SaveInAsync, () => service.SuggestAsync(request.ProjectName));
        // The place the agent had in mind, unless nobody could choose it anyway.
        _ = StartInAsync(request.Folder);
    }

    private async Task StartInAsync(string folder)
    {
        if (await _service.GetProblemAsync(folder) is null && Entry.Folder.Length == 0)
            Entry.Folder = folder;
    }

    public static string Note => $"This folder is on the {(App.IsConnectedToServer ? "Sovrant server" : "computer")}. It is not a Sovrant folder.";
    public FolderEntryViewModel Entry { get; }
    public bool IsWhereToSave => _request.Question == FolderQuestion.WhereToSave;
    public bool IsUseFolder => !IsWhereToSave;
    public bool CanKeep => _request.CanKeep;
    public string? Command => _request.Command;
    public bool HasSuggestion => IsWhereToSave && _request.SuggestedFolder is not null;
    public string SuggestionText => $"Save in Documents/{Path.GetFileName(_request.SuggestedFolder)}";
    public string? SuggestedFolder => _request.SuggestedFolder;
    public string KeepButtonText => _request.ProjectName is null ? "Add to my folders" : "Allow for this project";
    public string? KeepTip => CanKeep ? null : "Only the project's Lead can add folders to the project";
    public string KeepText => _request.ProjectName is null ? "Use this folder as my Save here folder"
        : "Use this folder as the project's Save here folder" + (CanKeep ? string.Empty : " (only the Lead can; it will be used for this chat)");

    public string Heading => IsWhereToSave
        ? $"Where should I save {Path.GetFileName(_request.Path)}?"
        : "Use a folder that isn't allowed yet?";

    public string Text => IsWhereToSave
        ? _request.ProjectName is null ? "No folder on disk is chosen yet." : "This project has no folders on disk yet."
        : $"{FolderWording.Wants(_request)} {_request.Path}. The folder {_request.Folder} is not on {(_request.ProjectName is null ? "your list" : "this project's list")}.";

    [ObservableProperty]
    private bool _isChoosing;

    [ObservableProperty]
    private bool _keep = true;

    [RelayCommand]
    private void Choose() => IsChoosing = true;

    [RelayCommand]
    private Task SaveInSuggested() => _request.SuggestedFolder is { } folder ? SaveInAsync(folder) : Task.CompletedTask;

    [RelayCommand]
    private void AllowForChat() => _answer(new(FolderChoice.AllowForChat));

    [RelayCommand]
    private void AllowAndKeep() => _answer(new(FolderChoice.AllowAndKeep));

    [RelayCommand]
    private void Decline() => _answer(FolderAnswer.Declined);

    private async Task<string?> SaveInAsync(string folder)
    {
        var problem = await _service.GetProblemAsync(folder);
        if (problem is null)
            _answer(new(CanKeep && Keep ? FolderChoice.AllowAndKeep : FolderChoice.AllowForChat, folder));
        return problem;
    }
}
