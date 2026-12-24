using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Desktop.ViewModels;

/// <summary>The card that asks whether a shell command may run, and whether to remember the answer (Phase 161).</summary>
public sealed partial class CommandQuestionViewModel(CommandApprovalOptions options, Action<ConfirmationDecision> answer) : ViewModelBase
{
    public string Command => options.Command;
    public bool CanRemember => options.CannotRemember is null;
    public bool CanAlwaysAllow => CanRemember && options.AlwaysPrefix is not null;
    public string AlwaysAllowText => $"Always allow commands starting with “{options.AlwaysPrefix}”";
    public string Note => options.CannotRemember ?? "You can undo any of these in Settings, under Remembered approvals.";

    [RelayCommand]
    private void AllowOnce() => answer(ConfirmationDecision.AllowOnce);

    [RelayCommand]
    private void AllowForChat() => answer(ConfirmationDecision.AllowForChat);

    [RelayCommand]
    private void AllowForHour() => answer(ConfirmationDecision.AllowForHour);

    [RelayCommand]
    private void AlwaysAllow() => answer(ConfirmationDecision.AlwaysAllow);

    [RelayCommand]
    private void Decline() => answer(ConfirmationDecision.Deny);
}

/// <summary>The commands and folders this person allowed for a chat or for an hour, in Settings.</summary>
public sealed partial class RememberedApprovalsViewModel(IRememberedApprovalService service) : ViewModelBase
{
    /// <summary>Null when connected to a server, which keeps its own.</summary>
    public static RememberedApprovalsViewModel? Create() =>
        App.Services?.GetService(typeof(IRememberedApprovalService)) is IRememberedApprovalService service ? new(service) : null;

    public ObservableCollection<RememberedApprovalItem> Items { get; } = [];

    [ObservableProperty]
    private bool _isEmpty;

    [RelayCommand]
    internal async Task LoadAsync()
    {
        var items = await service.ListAsync(App.SovrantUserId);
        Items.Clear();
        foreach (var item in items)
            Items.Add(item);
        IsEmpty = Items.Count == 0;
    }

    [RelayCommand]
    private async Task RevokeAsync(RememberedApprovalItem item)
    {
        await service.RevokeAsync(App.SovrantUserId, item.Id);
        await LoadAsync();
    }
}
