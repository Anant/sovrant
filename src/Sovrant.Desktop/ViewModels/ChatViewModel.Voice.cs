using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Desktop.Voice;
using Sovrant.Voice;

namespace Sovrant.Desktop.ViewModels;

/// <summary>What the microphone in the composer is doing.</summary>
public enum VoiceStep
{
    Idle,
    SetUp,
    Downloading,
    Listening,
    Writing,
    Message,
}

/// <summary>
/// Voice input (docs/design/desktop.html, Chat → Voice): speak a message. The words go into the message
/// box at the cursor and are never sent from here.
/// </summary>
public partial class ChatViewModel
{
    private VoiceInput? _voice;
    private IMicrophone? _microphone;
    private bool _canSetUpVoice;
    private DispatcherTimer? _voiceTimer;
    private DateTime _voiceStarted;
    private string _voiceChat = string.Empty;
    private CancellationTokenSource? _voiceWriting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVoiceActive), nameof(IsListening), nameof(IsWritingVoice), nameof(ShowVoiceCard),
        nameof(IsVoiceSetUp), nameof(IsVoiceMessage), nameof(IsVoiceDownloading), nameof(IsVoiceButtonEnabled), nameof(IsVoiceIdleButton),
        nameof(ShowComposerTools), nameof(VoiceTip))]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private VoiceStep _voiceStep;

    [ObservableProperty]
    private bool _showMicrophone;

    [ObservableProperty]
    private string _voiceTime = "0:00";

    [ObservableProperty]
    private string _voiceTitle = string.Empty;

    [ObservableProperty]
    private string _voiceText = string.Empty;

    /// <summary>The cursor in the message box, where spoken words go.</summary>
    [ObservableProperty]
    private int _caret;

    /// <summary>How loud the last moments were, newest last, drawn as bar heights.</summary>
    public System.Collections.ObjectModel.ObservableCollection<double> VoiceLevels { get; } = [];

    public bool IsVoiceActive => VoiceStep is VoiceStep.Listening or VoiceStep.Writing;
    public bool IsListening => VoiceStep == VoiceStep.Listening;
    public bool IsWritingVoice => VoiceStep == VoiceStep.Writing;
    public bool IsVoiceSetUp => VoiceStep == VoiceStep.SetUp;
    public bool IsVoiceDownloading => VoiceStep == VoiceStep.Downloading;
    public bool IsVoiceMessage => VoiceStep == VoiceStep.Message;
    public bool ShowVoiceCard => VoiceStep is VoiceStep.SetUp or VoiceStep.Downloading or VoiceStep.Message;
    public bool IsVoiceIdleButton => VoiceStep != VoiceStep.Listening;
    public bool IsVoiceButtonEnabled => VoiceStep is not (VoiceStep.Writing or VoiceStep.Downloading);
    public bool ShowComposerTools => !IsVoiceActive;
    public string VoiceTip => IsListening ? "Done (Ctrl+Shift+M)" : "Speak your message (Ctrl+Shift+M)";
    public string VoiceSetUpText =>
        $"Sovrant turns your speech into text on this computer. It downloads a speech model once ({_voice?.Model.Size}). Recordings are not saved or sent anywhere else.";

    private void UseVoice(VoiceInput? voice, IMicrophone? microphone, bool canSetUp)
    {
        _voice = voice;
        _microphone = microphone;
        _canSetUpVoice = canSetUp;
        RefreshMicrophone();
    }

    /// <summary>Shows or hides the microphone, after Governance may have changed it.</summary>
    public void RefreshMicrophone() =>
        ShowMicrophone = _microphone is not null && _voice is not null && _voice.State != VoiceState.Off;

    [RelayCommand]
    private async Task ToggleVoiceAsync()
    {
        if (_voice is null || _microphone is null || IsSending) return;
        if (IsListening) { await FinishVoiceAsync(); return; }
        if (!IsVoiceButtonEnabled) return;

        RefreshMicrophone();
        switch (_voice.State)
        {
            case VoiceState.On:
                Listen();
                break;
            case VoiceState.NotSetUp when _canSetUpVoice:
                OnPropertyChanged(nameof(VoiceSetUpText));
                VoiceStep = VoiceStep.SetUp;
                break;
            case VoiceState.NotSetUp:
                SayAboutVoice("Voice isn’t set up yet", "Ask an admin to turn it on under Governance.");
                break;
            default:
                break;
        }
    }

    [RelayCommand]
    private async Task SetUpVoiceAsync()
    {
        if (_voice is null || !_canSetUpVoice) return;
        var model = _voice.Model;
        VoiceStep = VoiceStep.Downloading;
        VoiceText = $"0 MB of {model.Size}. You can keep typing.";
        var chat = SessionId;
        try
        {
            var progress = new Progress<long>(bytes => VoiceText = $"{bytes / 1_048_576} MB of {model.Size}. You can keep typing.");
            await _voice.SetUpAsync(model, progress);
        }
        catch (VoiceException ex)
        {
            SayAboutVoice("Voice isn’t ready", ex.Message);
            return;
        }

        VoiceStep = VoiceStep.Idle;
        if (chat == SessionId) Listen();
    }

    /// <summary>Esc, Cancel, or leaving the chat: stop listening and keep nothing.</summary>
    [RelayCommand]
    public void CancelVoice()
    {
        if (VoiceStep == VoiceStep.Downloading) return;
        _voiceTimer?.Stop();
        _voiceWriting?.Cancel();
        _voiceWriting = null;
        _microphone?.Cancel();
        VoiceStep = VoiceStep.Idle;
    }

    private void Listen()
    {
        if (_microphone is null) return;
        if (!_microphone.Start())
        {
            SayAboutVoice("Sovrant can’t use your microphone",
                "Check that a microphone is connected and that your system settings allow Sovrant to use it, then try again.");
            return;
        }

        _voiceChat = SessionId;
        _voiceStarted = DateTime.UtcNow;
        VoiceTime = "0:00";
        VoiceLevels.Clear();
        for (var i = 0; i < 16; i++) VoiceLevels.Add(3);
        VoiceStep = VoiceStep.Listening;
        if (_voiceTimer is null)
        {
            _voiceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _voiceTimer.Tick += async (_, _) => await TickVoiceAsync();
        }
        _voiceTimer.Start();
    }

    private async Task TickVoiceAsync()
    {
        if (_microphone is null || !IsListening) return;
        var level = _microphone.Poll();
        VoiceLevels.RemoveAt(0);
        VoiceLevels.Add(Math.Max(3, Math.Round(level * 20)));
        var elapsed = DateTime.UtcNow - _voiceStarted;
        VoiceTime = $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
        if (elapsed >= VoiceInput.MaxRecording) await FinishVoiceAsync();
    }

    private async Task FinishVoiceAsync()
    {
        if (_voice is null || _microphone is null || !IsListening) return;
        _voiceTimer?.Stop();
        var recording = _microphone.Stop();
        var chat = _voiceChat;
        using var writing = _voiceWriting = new CancellationTokenSource();
        VoiceStep = VoiceStep.Writing;
        try
        {
            // Whisper is busy work; keep it off the thread that draws.
            var words = await Task.Run(() => _voice.TranscribeAsync(recording, writing.Token), writing.Token);
            if (writing.IsCancellationRequested || chat != SessionId) return;
            VoiceStep = VoiceStep.Idle;
            if (words.Length == 0)
            {
                SayAboutVoice("Nothing to write out", "Sovrant didn’t hear any words. Check your microphone and try again.");
                return;
            }

            var (text, caret) = Sovrant.Voice.VoiceText.Insert(InputText, Caret, words);
            InputText = text;
            Caret = caret;
            MessageBoxFocusWanted?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (VoiceException ex)
        {
            SayAboutVoice("Voice didn’t work", ex.Message);
        }
        finally
        {
            if (_voiceWriting == writing)
            {
                _voiceWriting = null;
                if (IsWritingVoice) VoiceStep = VoiceStep.Idle;
            }
        }
    }

    /// <summary>Asks the view to focus the message box without moving the cursor.</summary>
    public event Action? MessageBoxFocusWanted;

    private void SayAboutVoice(string title, string text)
    {
        VoiceTitle = title;
        VoiceText = text;
        VoiceStep = VoiceStep.Message;
    }
}
