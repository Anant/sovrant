using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views.Shared;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Web.Adapters;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 161: folder lists and folder questions, on Desktop and in the Web approval routing.</summary>
public sealed class FolderQuestionTests
{
    private const string SystemFolder = "/etc";
    private const string Documents = "/home/me/Documents/Sovrant";

    /// <summary>One list and one chat, in memory. Only <see cref="SystemFolder"/> is refused.</summary>
    private sealed class MemoryFolders : IFolderService
    {
        private readonly List<string> _listed = [];
        private readonly List<string> _added = [];
        private string? _saveHere;

        public event EventHandler? Changed;

        public Task<ChatFolders> GetForChatAsync(string? userId, string? sessionId, CancellationToken ct = default) => Task.FromResult(Now([.. _added]));
        public Task<ChatFolders> GetAsync(FolderOwner owner, string ownerId, CancellationToken ct = default) => Task.FromResult(Now([]));
        private ChatFolders Now(IReadOnlyList<string> added) => new(FolderOwner.Person, null, [.. _listed], added, _saveHere, AsksFirst: true);

        public Task<string?> AddAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default)
        {
            if (Problem(folder) is { } problem) return Task.FromResult<string?>(problem);
            _listed.Add(folder);
            _saveHere ??= folder;
            return Done();
        }

        public Task<string?> SetAsync(FolderOwner owner, string ownerId, IReadOnlyList<string> folders, string? saveHere, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default) { _listed.Remove(folder); return Done(); }
        public Task<string?> SetSaveHereAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default) { _saveHere = folder; return Done(); }
        public Task<string?> AddForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default) { _added.Add(folder); return Done(); }
        public Task RemoveForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default) { _added.Remove(folder); return Done(); }
        public Task<bool> CanEditAsync(FolderOwner owner, string ownerId, string userId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<string?> GetProblemAsync(string folder, CancellationToken ct = default) => Task.FromResult(Problem(folder));
        private static string? Problem(string folder) => folder == SystemFolder ? "That is a system folder." : null;
        public Task<string?> SuggestAsync(string? projectName = null, CancellationToken ct = default) => Task.FromResult<string?>(Documents);
        public Task<string?> DescribeAdminLimitAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);

        private Task<string?> Done()
        {
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.FromResult<string?>(null);
        }
    }

    private static FolderRequest Request(FolderQuestion question, string folder = "/work/other", bool canKeep = true) =>
        new(question, folder + "/a.txt", folder, Writes: true, Command: null, ProjectName: "Site", canKeep, Documents);

    [AvaloniaFact]
    public async Task AFolderList_AddsRemovesAndMovesSaveHere()
    {
        using var vm = FolderListViewModel.ForTest(new MemoryFolders(), FolderOwner.Person, "me");
        await vm.LoadAsync();
        Assert.True(vm.HasNotice);

        await vm.Entry.UseAsync("/work/a");
        await vm.Entry.UseAsync("/work/b");
        Assert.Equal("/work/a", Assert.Single(vm.Rows, r => r.IsSaveHere).Path);
        Assert.False(vm.HasNotice);

        await vm.SaveInCommand.ExecuteAsync(vm.Rows[1]);
        Assert.Equal("/work/b", vm.SaveHere);
        await vm.RemoveCommand.ExecuteAsync(vm.Rows[0]);
        Assert.Equal("/work/b", Assert.Single(vm.Rows).Path);
    }

    [AvaloniaFact]
    public async Task ASystemFolder_IsRefused_AndTheSafeOneCanBeUsedInstead()
    {
        using var vm = FolderListViewModel.ForTest(new MemoryFolders(), FolderOwner.Person, "me");

        await vm.Entry.UseAsync(SystemFolder);
        Assert.Empty(vm.Rows);
        Assert.Equal($"That is a system folder. Try {Documents} instead.", vm.Entry.ProblemText);

        await vm.Entry.UseSuggestionCommand.ExecuteAsync(null);
        Assert.Equal(Documents, Assert.Single(vm.Rows).Path);
        Assert.False(vm.Entry.HasProblem);
    }

    [AvaloniaFact]
    public async Task TheChip_FollowsChangesMadeElsewhere()
    {
        var service = new MemoryFolders();
        using var vm = FolderListViewModel.ForTest(service, FolderOwner.Person, "me", sessionId: () => "chat-1");
        await vm.LoadAsync();
        Assert.True(vm.AsksForAll);

        await service.AddForChatAsync("me", "chat-1", "/work/a");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Folders: 1", vm.ChipText);
        Assert.False(vm.AsksForAll);
    }

    [AvaloniaFact]
    public void OnlySomeoneWhoMayEditTheProject_CanAddToIt()
    {
        FolderAnswer? answer = null;
        var vm = new FolderQuestionViewModel(Request(FolderQuestion.UseFolder, canKeep: false), new MemoryFolders(), a => answer = a);
        var window = new Window { Content = new FolderQuestionView { DataContext = vm } };
        window.Show();

        var buttons = window.GetLogicalDescendants().OfType<Button>().ToList();
        Assert.False(buttons.Single(b => Equals(b.Content, "Allow for this project")).IsEffectivelyEnabled);
        buttons.Single(b => Equals(b.Content, "Allow for this chat")).Command!.Execute(null);

        Assert.Equal(new FolderAnswer(FolderChoice.AllowForChat), answer);
        window.Close();
    }

    [AvaloniaFact]
    public async Task WhereToSave_RefusesASystemFolder_AndKeepsTheChosenOne()
    {
        FolderAnswer? answer = null;
        var vm = new FolderQuestionViewModel(Request(FolderQuestion.WhereToSave, SystemFolder), new MemoryFolders(), a => answer = a);
        Assert.Empty(vm.Entry.Folder);

        await vm.Entry.UseAsync(SystemFolder);
        Assert.Null(answer);
        Assert.True(vm.Entry.HasSuggestion);

        await vm.Entry.UseAsync("/work/a");
        Assert.Equal(new FolderAnswer(FolderChoice.AllowAndKeep, "/work/a"), answer);
    }

    [Fact]
    public async Task OnWeb_AFolderQuestion_GoesOnlyToTheChatsOwner()
    {
        var handler = new BlazorConfirmationHandler();
        var alice = new List<ConfirmationRequest>();
        var bob = new List<ConfirmationRequest>();
        using var a = handler.Subscribe("alice@example.com", () => "s-alice", alice.Add);
        using var b = handler.Subscribe("bob@example.com", () => "s-bob", bob.Add);

        Task<FolderAnswer> Ask()
        {
            using (SessionContext.Push(new SessionConfig { SessionId = "s-alice", OwnerUserId = "alice@example.com" }))
                return handler.RequestFolderAsync(Request(FolderQuestion.UseFolder), TestContext.Current.CancellationToken);
        }

        var allowed = Ask();
        Assert.Single(alice).AnswerFolder(new(FolderChoice.AllowForChat));
        Assert.Equal(FolderChoice.AllowForChat, (await allowed).Choice);

        var denied = Ask();
        alice[1].AnswerFolder(FolderAnswer.Declined);
        Assert.Equal(FolderChoice.Decline, (await denied).Choice);
        Assert.Empty(bob);
    }

    [Fact]
    public async Task OnWeb_WithoutAKnownOwner_TheAnswerIsNo()
    {
        var answer = await new BlazorConfirmationHandler().RequestFolderAsync(Request(FolderQuestion.UseFolder), TestContext.Current.CancellationToken);
        Assert.Equal(FolderChoice.Decline, answer.Choice);
    }
}
