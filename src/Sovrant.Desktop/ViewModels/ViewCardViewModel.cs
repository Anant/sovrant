using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Mcp.Views;
using Sovrant.Runtime.Preferences;

namespace Sovrant.Desktop.ViewModels;

public enum ViewCardState { Asking, Loading, Shown, TextOnly, Failed, Unavailable }

/// <summary>Phase 102 — an integration's view under a reply: asked about first, then shown.</summary>
public partial class ViewCardViewModel(
    IntegrationView view,
    Func<IntegrationView, CancellationToken, Task<ViewDocument?>> load,
    IUserPreferenceStore? preferences,
    string userId,
    string? unavailable) : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAsking))]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    [NotifyPropertyChangedFor(nameof(IsOffered))]
    [NotifyPropertyChangedFor(nameof(Words))]
    [NotifyPropertyChangedFor(nameof(HasWords))]
    private ViewCardState _state = unavailable is null ? ViewCardState.Asking : ViewCardState.Unavailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Height))]
    [NotifyPropertyChangedFor(nameof(LargeLabel))]
    private bool _isLarge;

    /// <summary>The page to show, once the person has agreed.</summary>
    [ObservableProperty]
    private string? _page;

    public string Server => view.Server;
    public bool IsAsking => State == ViewCardState.Asking;
    public bool IsShown => State == ViewCardState.Shown;
    public bool IsOffered => State != ViewCardState.TextOnly;
    public string Question => $"Show an interactive view from {Server}?";
    public string Explanation => $"The {Server} integration wants to show its own screen in this chat. It runs in a closed box: it can't see your chat, files or sign-in.";
    public string AlwaysLabel => $"Always for {Server}";
    public string MadeBy => $"Shown by the {Server} integration, not by Sovrant. It can't see your chat, files or sign-in.";
    public double Height => IsLarge ? 640 : 320;
    public string LargeLabel => IsLarge ? "Close large" : "Open large";
    public bool HasWords => Words.Length > 0;

    public string Words => State switch
    {
        ViewCardState.Loading => $"Loading the view from {Server}…",
        ViewCardState.Failed => $"The view from {Server} could not be shown. The text answer is above.",
        ViewCardState.Unavailable => $"{Server} has a view for this, but {unavailable} The text answer is above.",
        _ => string.Empty,
    };

    /// <summary>Shows it without asking when Governance or an earlier "Always" says so.</summary>
    public async Task ShowIfAllowedAsync(IntegrationViewMode mode)
    {
        if (State != ViewCardState.Asking) return;
        if (mode == IntegrationViewMode.Always
            || (preferences is not null && await IntegrationViewChoices.IsAlwaysAsync(preferences, userId, Server)))
        {
            await ShowAsync();
        }
    }

    [RelayCommand]
    private async Task ShowAsync()
    {
        State = ViewCardState.Loading;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var document = await load(view, timeout.Token);
            if (document is null)
            {
                State = ViewCardState.Failed;
                return;
            }
            Page = ViewHostPage.Build(document, view, Application.Current?.ActualThemeVariant != ThemeVariant.Light);
            State = ViewCardState.Shown;
        }
        catch (Exception)
        {
            State = ViewCardState.Failed;
        }
    }

    [RelayCommand]
    private async Task AlwaysShowAsync()
    {
        if (preferences is not null)
            await IntegrationViewChoices.AllowAlwaysAsync(preferences, userId, Server);
        await ShowAsync();
    }

    [RelayCommand]
    private void TextOnly()
    {
        IsLarge = false;
        Page = null;
        State = ViewCardState.TextOnly;
    }

    [RelayCommand]
    private void ToggleLarge() => IsLarge = !IsLarge;
}
