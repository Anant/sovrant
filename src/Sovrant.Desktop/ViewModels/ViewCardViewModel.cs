using System.Text.Json;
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
    string? unavailable,
    ViewCallHandler? call = null) : ViewModelBase
{
    private TaskCompletionSource<bool>? _answer;
    private bool _busy;

    /// <summary>What the view is asking to run, while the person decides.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAskingToRun))]
    [NotifyPropertyChangedFor(nameof(RunQuestion))]
    private string? _askedTool;

    [ObservableProperty]
    private string? _askedArguments;

    public bool IsAskingToRun => AskedTool is not null;
    public string RunQuestion => $"The {Server} view wants to run {AskedTool}";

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
            Page = ViewHostPage.Build(document, view, Application.Current?.ActualThemeVariant != ThemeVariant.Light, call is not null);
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
        _answer?.TrySetResult(false);
        IsLarge = false;
        Page = null;
        State = ViewCardState.TextOnly;
    }

    [RelayCommand]
    private void ToggleLarge() => IsLarge = !IsLarge;

    [RelayCommand]
    private void AllowRun() => _answer?.TrySetResult(true);

    [RelayCommand]
    private void DenyRun() => _answer?.TrySetResult(false);

    /// <summary>
    /// A message from the view's page. Anything in the page could have sent it, so it only ever starts a request the
    /// person is asked about. Returns the script that answers it, or null when there is nothing to answer.
    /// </summary>
    public async Task<string?> HandleAsync(string? message)
    {
        if (call is null || State != ViewCardState.Shown || Read(message) is not { } request) return null;

        // One at a time, so a view can't stack up requests.
        if (_busy)
            return ViewHostPage.Reply(request.Id, IntegrationViewActions.Refusal("Sovrant is still busy with this view's last request."));
        _busy = true;
        try
        {
            var result = await call(Server, request.Name, request.Arguments, async ct =>
            {
                var answer = _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var stopped = ct.Register(() => answer.TrySetResult(false));
                AskedArguments = request.Arguments;
                AskedTool = request.Name;
                var allowed = await answer.Task;
                AskedTool = null;
                return allowed;
            });
            return ViewHostPage.Reply(request.Id, result);
        }
        finally
        {
            _busy = false;
        }
    }

    private static (int Id, string Name, string Arguments)? Read(string? message)
    {
        if (message is not { Length: > 0 and < 40_000 }) return null;
        try
        {
            using var json = JsonDocument.Parse(message);
            var root = json.RootElement;
            return root.GetProperty("call").TryGetInt32(out var id)
                && root.GetProperty("name").GetString() is { } name
                && root.GetProperty("arguments").GetString() is { } arguments
                    ? (id, name, arguments)
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
