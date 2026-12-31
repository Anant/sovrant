using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views.Shared;

/// <summary>
/// The card for an integration's view. The web view is made only once the person has agreed to see it, with an empty
/// profile of its own, and it is never allowed to leave the page Sovrant gave it.
/// </summary>
public partial class ViewCardView : UserControl
{
    private ViewCardViewModel? _card;

    public ViewCardView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Border>("Frame")?.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
    }

    // A web view keeps the wheel to itself, which would stop the chat wherever the pointer crossed one. It gets the wheel
    // only when opened large.
    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_card is not { IsLarge: false } || this.FindAncestorOfType<ScrollViewer>() is not { } chat) return;
        chat.Offset = chat.Offset.WithY(Math.Max(0, chat.Offset.Y - (e.Delta.Y * 50)));
        e.Handled = true;
    }

    /// <summary>Why this computer can't show views, or null when it can.</summary>
    public static string? Unavailable()
    {
        WebViewAdapterType[] engines = OperatingSystem.IsWindows() ? [WebViewAdapterType.WebView2]
            : OperatingSystem.IsMacOS() ? [WebViewAdapterType.WkWebView]
            : [WebViewAdapterType.WpeWebKit, WebViewAdapterType.WebKitGtk];
        if (engines.Any(e => WebViewAdapterInfo.GetAdapterInfo(e).IsInstalled)) return null;
        return OperatingSystem.IsLinux()
            ? "showing it needs WPE WebKit or WebKitGTK on this computer."
            : "this computer has no web view to show it in.";
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_card is not null) _card.PropertyChanged -= OnCardChanged;
        _card = DataContext as ViewCardViewModel;
        if (_card is not null) _card.PropertyChanged += OnCardChanged;
        Show();
    }

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewCardViewModel.Page)) Show();
    }

    private void Show()
    {
        if (this.FindControl<Border>("Frame") is not { } frame) return;
        frame.Child = null;
        if (_card?.Page is not { } page) return;

        var web = new NativeWebView();
        web.EnvironmentRequested += (_, args) => Lock(args);
        web.NavigationStarted += (_, args) =>
        {
            if (args.Request is { } to && to.Scheme is not ("about" or "data")) args.Cancel = true;
        };
        web.NewWindowRequested += (_, args) => args.Handled = true;
        var card = _card;
        web.WebMessageReceived += async (_, args) =>
        {
            try
            {
                if (await card.HandleAsync(args.Body) is { } reply && card.IsShown)
                    await web.InvokeScript(reply);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError(ex.ToString());
            }
        };
        web.AdapterCreated += (_, _) => web.NavigateToString(page);
        // WebKitGTK drawing off screen is only told its size when that changes, and stays 1 by 1 until it is.
        if (OperatingSystem.IsLinux()) web.NavigationCompleted += async (_, _) => await ResizeAsync(web);
        frame.Child = web;
    }

    private static async Task ResizeAsync(NativeWebView web)
    {
        web.Margin = new Thickness(0, 0, 1, 0);
        await Task.Delay(100);
        web.Margin = default;
    }

    private static void Lock(WebViewEnvironmentRequestedEventArgs args)
    {
        args.EnableDevTools = false;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sovrant", "view-profile");
        switch (args)
        {
            case GtkWebViewEnvironmentRequestedEventArgs gtk:
                gtk.EphemeralDataManager = true;
                // Drawn off screen, so it scrolls and clips with the chat instead of floating over it.
                gtk.ExperimentalOffscreen = true;
                break;
            case LinuxWpeWebViewEnvironmentRequestedEventArgs wpe:
                wpe.DataDirectory = folder;
                wpe.CacheDirectory = folder;
                break;
            case WindowsWebView2EnvironmentRequestedEventArgs windows:
                windows.IsInPrivateModeEnabled = true;
                windows.UserDataFolder = folder;
                break;
            case AppleWKWebViewEnvironmentRequestedEventArgs apple:
                apple.NonPersistentDataStore = true;
                break;
        }
    }
}
