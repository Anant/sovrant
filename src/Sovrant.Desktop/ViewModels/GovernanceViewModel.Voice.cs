using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Voice;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Governance → Voice input: whether people can speak messages, and with which model.</summary>
public partial class GovernanceViewModel
{
    private VoiceInput? _voice;

    [ObservableProperty]
    private bool _isVoiceOn;

    [ObservableProperty]
    private bool _isVoiceBase = true;

    [ObservableProperty]
    private bool _isVoiceSmall;

    [ObservableProperty]
    private bool _isVoiceBusy;

    [ObservableProperty]
    private string _voiceNote = string.Empty;

    private void LoadVoice(VoiceInput? voice)
    {
        _voice = voice;
        if (voice is null) return;
        IsVoiceOn = voice.State == VoiceState.On;
        ShowVoiceModel(voice.Model);
        VoiceNote = IsVoiceOn ? "Downloaded and ready. English." : string.Empty;
    }

    [RelayCommand]
    private async Task ToggleVoiceInputAsync()
    {
        if (_voice is null) return;
        if (!IsVoiceOn) { await UseVoiceModelAsync(_voice.Model); return; }
        try
        {
            _voice.TurnOff();
            IsVoiceOn = false;
            VoiceNote = string.Empty;
        }
        catch (VoiceException ex) { VoiceNote = ex.Message; }
    }

    [RelayCommand]
    private Task ChooseVoiceModelAsync(string key) => UseVoiceModelAsync(VoiceModel.From(key));

    private async Task UseVoiceModelAsync(VoiceModel model)
    {
        if (_voice is null || IsVoiceBusy) return;
        IsVoiceBusy = true;
        IsVoiceOn = true;
        ShowVoiceModel(model);
        try
        {
            var progress = new Progress<long>(bytes =>
            {
                if (IsVoiceBusy) VoiceNote = $"Downloading: {bytes / 1_048_576} MB of {model.Size}.";
            });
            await _voice.SetUpAsync(model, progress);
            IsVoiceBusy = false;
            VoiceNote = "Downloaded and ready. English.";
        }
        catch (VoiceException ex)
        {
            IsVoiceBusy = false;
            IsVoiceOn = _voice.State == VoiceState.On;
            ShowVoiceModel(_voice.Model);
            VoiceNote = ex.Message;
        }
    }

    private void ShowVoiceModel(VoiceModel model)
    {
        IsVoiceBase = model == VoiceModel.Base;
        IsVoiceSmall = model == VoiceModel.Small;
    }
}
