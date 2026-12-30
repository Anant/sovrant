using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 146 step 2 — files attached to a chat in the Desktop app.</summary>
public sealed class DesktopChatFilesTests
{
    [AvaloniaFact]
    public async Task AttachedFiles_Show_Above_The_Box_And_On_The_Sent_Message()
    {
        var root = Path.Combine(Path.GetTempPath(), "sovrant-ui-files-" + Guid.NewGuid().ToString("N"));
        using var store = new LocalChatFileStore(root, maxFileBytes: 100);
        var context = new ActiveContextViewModel(Empty<IWorkspaceService>.Create(), Empty<IProjectService>.Create(), Empty<IPrincipalAccessor>.Create());
        using var chat = new ChatViewModel(Empty<IRuntimeSessionPool>.Create(), Empty<ISessionStore>.Create(), Empty<IAuditStore>.Create(),
            null!, context, new ActiveSessionsViewModel(), new SovrantConfig(), chatFiles: store);
        var window = new Window { Width = 1100, Height = 760, Content = new ChatView { DataContext = chat } };
        window.Show();
        try
        {
            static Func<Task<Stream>> Content(string text) => () => Task.FromResult<Stream>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
            await chat.AttachAsync([("prices.csv", 4, Content("a,b\n")), ("backup.tar", 200, Content(new string('x', 200)))]);
            var message = new MessageViewModel { Role = "user", Text = "What is in it?" };
            message.Files = [new ChatFile("f", "june.csv", 13_000, DateTimeOffset.UtcNow, null, ["m1"])];
            chat.Messages.Add(message);
            chat.HasMessages = true;
            Dispatcher.UIThread.RunJobs();
            using (var frame = window.CaptureRenderedFrame())
            {
                if (Environment.GetEnvironmentVariable("SOVRANT_UI_SHOTS") is { Length: > 0 } shots)
                    frame?.Save(Path.Combine(shots, "desktop-files.png"), PngBitmapEncoderOptions.Default);
            }

            var texts = window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains("prices.csv", texts);
            Assert.Contains("4 B · ready", texts);
            Assert.Contains("Larger than 0 MB", texts);
            Assert.Contains("june.csv", texts);

            await chat.RemoveAttachmentCommand.ExecuteAsync(chat.Attachments[0]);
            Assert.Empty(await store.ListAsync(chat.SessionId, TestContext.Current.CancellationToken));
        }
        finally
        {
            window.Close();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
