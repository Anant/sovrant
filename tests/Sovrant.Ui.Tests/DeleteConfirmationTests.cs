using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Session;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 154: deleting a conversation always asks first. Nothing is removed until the person confirms.</summary>
public sealed class DeleteConfirmationTests
{
    [Fact]
    public async Task Confirm_RunsTheDeleteOnlyAfterTheButtonIsPressed()
    {
        var dialog = new SessionFolderDialogViewModel();
        var deleted = 0;

        dialog.OpenConfirm("Delete “Kickoff notes”?", "This conversation and its messages will be deleted. It can't be undone.", "Delete",
            () => { deleted++; return Task.CompletedTask; });

        Assert.True(dialog.IsOpen);
        Assert.True(dialog.IsConfirmOpen);
        Assert.Equal(0, deleted);

        await dialog.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal(1, deleted);
        Assert.False(dialog.IsOpen);
    }

    [Fact]
    public async Task Cancel_DeletesNothing_AndCannotBeConfirmedLater()
    {
        var dialog = new SessionFolderDialogViewModel();
        var deleted = 0;
        dialog.OpenConfirm("Delete?", "Sure?", "Delete", () => { deleted++; return Task.CompletedTask; });

        dialog.CloseCommand.Execute(null);
        await dialog.ConfirmCommand.ExecuteAsync(null); // a stray confirm after cancelling does nothing

        Assert.Equal(0, deleted);
        Assert.False(dialog.IsOpen);
    }

    [Fact]
    public void OpeningAnotherDialog_ReplacesTheConfirmation()
    {
        var dialog = new SessionFolderDialogViewModel();
        dialog.OpenConfirm("Delete?", "Sure?", "Delete", () => Task.CompletedTask);

        dialog.OpenShortcuts();

        Assert.False(dialog.IsConfirmOpen);
        Assert.True(dialog.IsShortcutsOpen);
    }

    [Fact]
    public void DeletingAFolder_AsksFirst_AndSaysNothingInsideIsDeleted()
    {
        var sidebar = new SidebarViewModel(
            Empty<ISessionStore>.Create(), new Sovrant.Runtime.Config.SovrantConfig(),
            new ActiveContextViewModel(Empty<Sovrant.Runtime.Workspaces.IWorkspaceService>.Create(), Empty<Sovrant.Runtime.Projects.IProjectService>.Create(), Empty<Sovrant.Runtime.Auth.IPrincipalAccessor>.Create()),
            Empty<Sovrant.Runtime.Preferences.IUserPreferenceStore>.Create(), Empty<Sovrant.Runtime.Providers.IProviderProfileStore>.Create(), Empty<Sovrant.Runtime.Mcp.ICredentialStore>.Create());
        var row = new SessionTreeRowViewModel(new SessionTreeRow(SessionTreeRowKind.Folder, "f1", "Pricing drafts", 0, null));

        sidebar.DeleteFolderCommand.Execute(row);

        Assert.True(sidebar.FolderDialog.IsConfirmOpen);
        Assert.Contains("Pricing drafts", sidebar.FolderDialog.ConfirmHeading, StringComparison.Ordinal);
        Assert.Contains("No conversation is ever deleted", sidebar.FolderDialog.ConfirmMessage, StringComparison.Ordinal);
    }
}
