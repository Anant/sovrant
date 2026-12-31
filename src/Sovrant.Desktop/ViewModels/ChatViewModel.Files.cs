using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.ChatFiles;

namespace Sovrant.Desktop.ViewModels;

/// <summary>A file waiting to go with the next message.</summary>
public sealed partial class AttachmentViewModel : ObservableObject
{
    public AttachmentViewModel(string name, long size)
    {
        Name = name;
        Size = size;
    }

    public string Name { get; }
    public long Size { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(CanRemove))]
    private ChatFile? _file;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State), nameof(CanRemove), nameof(HasProblem))]
    private string? _problem;

    public bool HasProblem => Problem is not null;
    public bool CanRemove => File is not null || Problem is not null;
    public string State => Problem ?? (File is null ? "Uploading" : $"{ChatFile.SizeText(Size)} · ready");
}

/// <summary>Phase 146 step 2 — files attached to a chat (docs/design/desktop.html, Chat → Attached files).</summary>
public partial class ChatViewModel
{
    private readonly IChatFiles? _chatFiles;

    /// <summary>Files of a message being sent again, which go with the new copy.</summary>
    private IReadOnlyList<ChatFile> _filesAgain = [];

    public ObservableCollection<AttachmentViewModel> Attachments { get; } = [];

    public bool HasAttachments => Attachments.Count > 0 || AttachProblem is not null;

    /// <summary>Why files were left out, when there are too many.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAttachments))]
    private string? _attachProblem;

    private bool Uploading => Attachments.Any(a => a.File is null && a.Problem is null);

    /// <summary>Uploads files the person chose or dropped. Each opens its own stream.</summary>
    public async Task AttachAsync(IReadOnlyList<(string Name, long Size, Func<Task<Stream>> Open)> picked)
    {
        ArgumentNullException.ThrowIfNull(picked);
        if (_chatFiles is null) return;

        AttachProblem = null;
        var chat = SessionId;
        var room = ChatFileLimits.PerMessage - Attachments.Count(a => !a.HasProblem);
        if (picked.Count > room)
            AttachProblem = $"A message can have up to {ChatFileLimits.PerMessage} files.";

        var added = picked.Take(Math.Max(room, 0)).Select(p => (p.Open, Item: new AttachmentViewModel(p.Name, p.Size))).ToList();
        added.ForEach(a => Attachments.Add(a.Item));
        AttachmentsChanged();

        foreach (var (open, item) in added)
        {
            try
            {
                if (item.Size > _chatFiles.MaxFileBytes)
                    throw new ChatFileException($"Larger than {_chatFiles.MaxFileBytes / (1024 * 1024)} MB");
                await using var content = await open();
                item.File = await _chatFiles.AddAsync(chat, item.Name, content, App.SovrantUserId);
            }
            catch (Exception ex) when (ex is ChatFileException or IOException or UnauthorizedAccessException or HttpRequestException)
            {
                item.Problem = ex.Message;
            }
            AttachmentsChanged();
        }
    }

    [RelayCommand]
    private async Task RemoveAttachmentAsync(AttachmentViewModel? item)
    {
        if (item is null) return;
        AttachProblem = null;
        Attachments.Remove(item);
        if (item.File is { } file && _chatFiles is not null)
        {
            try
            {
                await _chatFiles.RemoveAsync(SessionId, file.Id);
            }
            catch (Exception ex) when (ex is ChatFileException or IOException or HttpRequestException)
            {
                AttachProblem = ex.Message;
            }
        }
        AttachmentsChanged();
    }

    /// <summary>A file's content, for saving a copy of it. Null when it is gone.</summary>
    public async Task<Stream?> OpenFileAsync(ChatFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return _chatFiles is null ? null : await _chatFiles.OpenAsync(SessionId, file.Id);
    }

    private List<ChatFile> TakeReadyFiles()
    {
        var ready = Attachments.Where(a => a.File is not null).Select(a => a.File!).ToList();
        Attachments.Clear();
        AttachProblem = null;
        AttachmentsChanged();
        return ready;
    }

    private void AttachmentsChanged()
    {
        OnPropertyChanged(nameof(HasAttachments));
        SendCommand.NotifyCanExecuteChanged();
    }

    partial void OnSessionIdChanged(string value)
    {
        CancelVoice(); // a recording belongs to the chat it was started in
        _ = LoadWaitingFilesAsync(value);
        _ = Skills?.ReloadAsync();
    }

    /// <summary>The files added to this chat and not sent yet.</summary>
    private async Task LoadWaitingFilesAsync(string chat)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Attachments.Clear();
            AttachProblem = null;
            AttachmentsChanged();
        });
        if (_chatFiles is null) return;
        try
        {
            await App.RuntimeReady.Task;
            var files = await _chatFiles.ListAsync(chat);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (chat != SessionId) return;
                foreach (var file in files.Where(f => !f.Sent && Attachments.All(a => a.File?.Id != f.Id)))
                    Attachments.Add(new AttachmentViewModel(file.Name, file.Size) { File = file });
                AttachmentsChanged();
            });
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => AttachProblem = $"Couldn't read this chat's files: {ex.Message}");
        }
    }
}
