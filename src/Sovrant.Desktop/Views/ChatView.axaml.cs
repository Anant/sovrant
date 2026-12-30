using Sovrant.Rendering.FollowUps;
using System.Collections.Specialized;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class ChatView : UserControl
{
    public ChatView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;
        // Leaving the chat stops the microphone.
        DetachedFromVisualTree += (_, _) => (DataContext as ChatViewModel)?.CancelVoice();
        // Tunnel phase fires before the TextBox's own AcceptsReturn processing,
        // ensuring Enter sends and Shift+Enter inserts a newline.
        InputBox.AddHandler(KeyDownEvent, OnInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DropEvent, OnFileDrop);
    }

    /// <summary>A row of the composer's "+" menu was chosen: close the menu (the row's own command still runs).</summary>
    private async void OnAddToLibrary(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DocumentArtifactViewModel { FilePath: { } path } file } button)
            await Dialogs.AddToLibraryWindow.OpenAsync(button, file.DisplayName, () => File.ReadAllBytesAsync(path));
    }

    private void OnAddMenuItemClick(object? sender, RoutedEventArgs e) => ComposerPlus.Flyout?.Hide();

    // "Tools & integrations" opens the composer's Tools menu.
    private void OnToolsMenuClick(object? sender, RoutedEventArgs e)
    {
        ComposerPlus.Flyout?.Hide();
        if (ComposerChips.DataContext is SidebarViewModel { IsMcpDropdownOpen: false } chips)
            chips.ToggleMcpDropdownCommand.Execute(null);
    }

    private void OnSkillMenuClick(object? sender, RoutedEventArgs e)
    {
        ComposerPlus.Flyout?.Hide();
        Avalonia.Threading.Dispatcher.UIThread.Post(SkillsBar.OpenPicker);
    }

    // Phase 146 step 2: "+ → Attach files", files dropped on the chat, and Download on a sent file.
    private async void OnAttachClick(object? sender, RoutedEventArgs e)
    {
        ComposerPlus.Flyout?.Hide();
        if (DataContext is not ChatViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Attach files", AllowMultiple = true });
        await AttachAsync(vm, picked);
    }

    private static void OnFileDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File))
            e.DragEffects = DragDropEffects.Copy;
    }

    private async void OnFileDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is ChatViewModel vm && e.DataTransfer.TryGetFiles() is { } dropped)
        {
            e.Handled = true;
            await AttachAsync(vm, dropped.OfType<IStorageFile>().ToList());
        }
    }

    private static async Task AttachAsync(ChatViewModel vm, IReadOnlyList<IStorageFile> files)
    {
        var picked = new List<(string, long, Func<Task<Stream>>)>();
        foreach (var file in files)
        {
            var size = (long)((await file.GetBasicPropertiesAsync()).Size ?? 0);
            picked.Add((file.Name, size, file.OpenReadAsync));
        }
        if (picked.Count > 0)
            await vm.AttachAsync(picked);
    }

    private async void OnDownloadFileClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatFile file } || DataContext is not ChatViewModel vm
            || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = file.Name, ShowOverwritePrompt = true });
        if (target is null) return;
        try
        {
            await using var content = await vm.OpenFileAsync(file);
            if (content is null) return;
            await using var copy = await target.OpenWriteAsync();
            await content.CopyToAsync(copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            vm.AttachProblem = $"Couldn't save '{file.Name}': {ex.Message}";
        }
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        // No-op: MCP selection is managed globally by ActiveContextViewModel.
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (DataContext is not ChatViewModel vm)
            return;

        // Escape — drop a recording, or close the voice card
        if (e.Key == Key.Escape && (vm.IsVoiceActive || vm.ShowVoiceCard))
        {
            vm.CancelVoice();
            e.Handled = true;
            return;
        }

        // Ctrl+Shift+M — speak a message, then finish
        if (e.Key == Key.M && e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            if (vm.ShowMicrophone) vm.ToggleVoiceCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Escape — stop current turn
        if (e.Key == Key.Escape && vm.IsSending)
        {
            vm.StopCommand.Execute(null);
            e.Handled = true;
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Ctrl+L — clear chat
        if (ctrl && !shift && e.Key == Key.L)
        {
            vm.ClearChatCommand.Execute(null);
            InputBox?.Focus();
            e.Handled = true;
            return;
        }

        // Ctrl+N — new session (same as clear)
        if (ctrl && !shift && e.Key == Key.N)
        {
            vm.ClearChatCommand.Execute(null);
            InputBox?.Focus();
            e.Handled = true;
            return;
        }

        // Ctrl+Shift+C — copy last code block from assistant messages
        if (ctrl && shift && e.Key == Key.C)
        {
            _ = CopyLastCodeBlockAsync(vm);
            e.Handled = true;
        }
    }

    private async Task CopyLastCodeBlockAsync(ChatViewModel vm)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;

        // Walk messages in reverse to find the last code block in an assistant message.
        for (var i = vm.Messages.Count - 1; i >= 0; i--)
        {
            var msg = vm.Messages[i];
            if (msg.Role != "assistant" || string.IsNullOrEmpty(msg.Text))
                continue;

            var match = Regex.Match(msg.Text, @"```[\w]*\r?\n([\s\S]*?)```", RegexOptions.RightToLeft);
            if (match.Success)
            {
                await clipboard.SetValueAsync(DataFormat.Text,match.Groups[1].Value.TrimEnd());
                return;
            }
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is ChatViewModel vm)
        {
            vm.Messages.CollectionChanged += OnMessagesChanged;
            // Not when the reply ends: someone who scrolled up is still reading (see OnMessagesScrolled).
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ChatViewModel.IsSending) && vm.IsSending)
                    ScrollToBottom();
            };
            vm.TurnCompleted += () => InputBox?.Focus();
            vm.MessageBoxFocusWanted += () => InputBox?.Focus();
            vm.MessageBoxWanted += () =>
            {
                if (InputBox is not { } box) return;
                box.Focus();
                box.CaretIndex = box.Text?.Length ?? 0;
            };
        }
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScrollToBottom();
    }

    /// <summary>Keeps the newest text in view while a reply streams in, unless the person has scrolled up to read.</summary>
    private void OnMessagesScrolled(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y <= 0 || sender is not ScrollViewer scroller) return;
        var bottomBefore = scroller.Extent.Height - e.ExtentDelta.Y;
        var seenBefore = scroller.Offset.Y - e.OffsetDelta.Y + scroller.Viewport.Height - e.ViewportDelta.Y;
        if (bottomBefore - seenBefore < 20)
            scroller.ScrollToEnd();
    }

    private void ScrollToBottom()
    {
        if (MessageScroller is not null)
        {
            MessageScroller.ScrollToEnd();
        }
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            // Shift+Enter: insert a newline at the caret.
            if (sender is TextBox tb)
            {
                var pos = tb.CaretIndex;
                var text = tb.Text ?? string.Empty;
                tb.Text = text.Insert(pos, "\n");
                tb.CaretIndex = pos + 1;
            }
        }
        else
        {
            // Enter: send the message.
            if (DataContext is ChatViewModel vm && vm.SendCommand.CanExecute(null))
            {
                vm.SendCommand.Execute(null);
            }
        }

        e.Handled = true;
    }

    private async void OnCopyMessageClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: MessageViewModel msg } &&
            TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetValueAsync(DataFormat.Text, FollowUpReader.Strip(msg.Text));
        }
    }

    private async void OnCopyMessageButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MessageViewModel msg } &&
            TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetValueAsync(DataFormat.Text, FollowUpReader.Strip(msg.Text));
        }
    }

    // ── Phase 152: message versions and export ───────────────────────────────

    private Flyout? _regenerate;

    /// <summary>Whether the conversation can take a new version now (no reply is being written).</summary>
    private ChatViewModel? Idle => DataContext is ChatViewModel { IsSending: false } vm ? vm : null;

    private void OnEditClick(object? sender, RoutedEventArgs e)
    {
        if (Idle is null || sender is not Button { DataContext: MessageViewModel msg }) return;
        msg.Draft = msg.Text;
        msg.IsEditing = true;
    }

    private void OnCancelEditClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: MessageViewModel msg }) msg.IsEditing = false;
    }

    private async void OnSendEditClick(object? sender, RoutedEventArgs e)
    {
        if (Idle is { } vm && sender is Button { DataContext: MessageViewModel msg }) await vm.SendEditAsync(msg);
    }

    private async void OnEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: MessageViewModel msg }) return;
        if (e.Key == Key.Escape)
        {
            msg.IsEditing = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
        {
            e.Handled = true;
            if (Idle is { } vm) await vm.SendEditAsync(msg);
        }
    }

    private async void OnPreviousVersionClick(object? sender, RoutedEventArgs e)
    {
        if (Idle is { } vm && sender is Button { DataContext: MessageViewModel msg }) await vm.ShowVersionAsync(msg.Version?.PreviousId);
    }

    private async void OnNextVersionClick(object? sender, RoutedEventArgs e)
    {
        if (Idle is { } vm && sender is Button { DataContext: MessageViewModel msg }) await vm.ShowVersionAsync(msg.Version?.NextId);
    }

    private void OnRegenerateOpenClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MessageViewModel msg, Flyout: Flyout flyout }) return;
        msg.IsChoosingModel = false;
        msg.ChoicesLoaded = false;
        msg.Choices.Clear();
        _regenerate = flyout;
    }

    private async void OnTryAgainClick(object? sender, RoutedEventArgs e)
    {
        if (Idle is not { } vm || sender is not Button { DataContext: MessageViewModel { Question: { } question } }) return;
        FlyoutHiding.HideAfterClick(_regenerate);
        await vm.RegenerateAsync(question, model: null);
    }

    private async void OnOtherModelClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatViewModel vm || sender is not Button { DataContext: MessageViewModel msg }) return;
        msg.IsChoosingModel = !msg.IsChoosingModel;
        if (msg.IsChoosingModel) await vm.LoadModelChoicesAsync(msg);
        else msg.ChoicesLoaded = false;
    }

    private async void OnChooseModelClick(object? sender, RoutedEventArgs e)
    {
        if (Idle is not { } vm || sender is not Button { DataContext: Sovrant.Runtime.Providers.ModelPick pick } button) return;
        var reply = button.GetLogicalAncestors().OfType<ItemsControl>().FirstOrDefault()?.DataContext as MessageViewModel;
        if (reply?.Question is not { } question) return;
        FlyoutHiding.HideAfterClick(_regenerate);
        await vm.RegenerateAsync(question, pick);
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChatViewModel vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        var (title, write) = await vm.PrepareExportAsync();
        await new Dialogs.ExportWindow(title, write).ShowDialog(owner);
    }
}
