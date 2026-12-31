using CommunityToolkit.Mvvm.ComponentModel;
using Sovrant.Api.Ui;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Says why a page can't be shown.</summary>
public partial class PlaceholderViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _icon = string.Empty;

    /// <summary>Shown instead of a page that would show this app's own data, not the server's.</summary>
    public static PlaceholderViewModel NotWhileConnected() => new("Not available while connected", IconNames.Disk,
        "Sovrant is connected to a server, and this page doesn't work there yet. Chat, Projects, Settings and Help do. For everything else, open Sovrant on the server itself.");

    /// <summary>Shown when a page needs the server and it doesn't answer.</summary>
    public static PlaceholderViewModel ServerUnreachable() => new("Can't reach the server", IconNames.Warning,
        "Sovrant is connected to a server that isn't answering. Check your network, or ask whoever runs the server, then open the page again.");

    public PlaceholderViewModel(string title, string icon, string description)
    {
        _title = title;
        _icon = icon;
        _description = description;
    }
}
