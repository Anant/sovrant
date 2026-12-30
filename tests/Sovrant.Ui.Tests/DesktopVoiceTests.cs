using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Desktop.Voice;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Sovrant.Voice;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Voice input in the Desktop composer: speak, finish, and the words wait in the box.</summary>
public sealed class DesktopVoiceTests
{
    private sealed class Microphone : IMicrophone
    {
        public bool Recording { get; private set; }
        public bool Start() => Recording = true;
        public double Poll() => 0.5;
        public byte[] Stop() { Recording = false; return new byte[VoiceInput.SampleRate * 2]; }
        public void Cancel() => Recording = false;
    }

    private sealed class Recognizer : ISpeechRecognizer
    {
        public Task<string> RecognizeAsync(string modelPath, float[] samples, CancellationToken cancellationToken) =>
            Task.FromResult("and tell me which test broke it.");
        public void Dispose() { }
    }

    [AvaloniaFact]
    public async Task Speaking_Puts_Words_In_The_Box_And_Does_Not_Send_Them()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sovrant-ui-voice-" + Guid.NewGuid().ToString("N"));
        var model = "model"u8.ToArray();
        using var voice = new VoiceInput(directory, new Recognizer(), (_, _) => Task.FromResult<Stream>(new MemoryStream(model)));
        Directory.CreateDirectory(directory);
        var microphone = new Microphone();
        var context = new ActiveContextViewModel(Empty<IWorkspaceService>.Create(), Empty<IProjectService>.Create(), Empty<IPrincipalAccessor>.Create());
        using var chat = new ChatViewModel(Empty<IRuntimeSessionPool>.Create(), Empty<ISessionStore>.Create(), Empty<IAuditStore>.Create(),
            null!, context, new ActiveSessionsViewModel(), new SovrantConfig(), voice: voice, microphone: microphone);
        var view = new ChatView { DataContext = chat };
        var window = new Window { Width = 1100, Height = 760, Content = view };
        window.Show();
        try
        {
            Assert.True(chat.ShowMicrophone);

            // Not set up, and this person is not an admin: nothing records.
            await chat.ToggleVoiceCommand.ExecuteAsync(null);
            Assert.Equal("Voice isn’t set up yet", chat.VoiceTitle);
            Assert.False(microphone.Recording);
            chat.CancelVoice();

            // A stand-in model file, as if an admin had downloaded it.
            File.WriteAllBytes(Path.Combine(directory, VoiceModel.Base.FileName), model);
            File.WriteAllText(Path.Combine(directory, "voice.json"), """{"Enabled":true,"Model":"base"}""");

            // Typed, as a person would: the words must go in where the cursor was left.
            view.FindControl<TextBox>("InputBox")!.Focus();
            window.KeyTextInput("Check why the nightly build failed");
            Dispatcher.UIThread.RunJobs();
            await chat.ToggleVoiceCommand.ExecuteAsync(null);
            Assert.True(microphone.Recording);
            Assert.False(chat.SendCommand.CanExecute(null));
            Shot(window, "desktop-voice-listening.png");

            await chat.ToggleVoiceCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Check why the nightly build failed and tell me which test broke it.", chat.InputText);
            Assert.Empty(chat.Messages);
            Assert.True(chat.SendCommand.CanExecute(null));
            Shot(window, "desktop-voice-done.png");

            // Cancelling keeps nothing.
            await chat.ToggleVoiceCommand.ExecuteAsync(null);
            chat.CancelVoice();
            Assert.False(microphone.Recording);
            Assert.Equal(VoiceStep.Idle, chat.VoiceStep);

            // Turned off by an admin, the microphone goes.
            voice.TurnOff();
            chat.RefreshMicrophone();
            Assert.False(chat.ShowMicrophone);
        }
        finally
        {
            window.Close();
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void Shot(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        if (Environment.GetEnvironmentVariable("SOVRANT_UI_SHOTS") is { Length: > 0 } shots)
            frame?.Save(Path.Combine(shots, name), PngBitmapEncoderOptions.Default);
    }
}
