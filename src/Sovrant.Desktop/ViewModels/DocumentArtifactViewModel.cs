using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Sovrant.Api.Ui;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 66 — single document artifact rendered inline under a tool-use
/// row in the chat view. Backed by the JSON returned from
/// <c>DocumentGenerate</c> / <c>DocumentFromTemplate</c> / <c>DocumentPackage</c>.
/// </summary>
public partial class DocumentArtifactViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _format = string.Empty;

    [ObservableProperty]
    private string _sizeText = string.Empty;

    [ObservableProperty]
    private string _icon = IconNames.File;

    [ObservableProperty]
    private string? _accessUrl;

    [ObservableProperty]
    private string? _localPath;

    [ObservableProperty]
    private string? _templateId;

    /// <summary>The file on this computer, when the card points at one.</summary>
    public string? FilePath => LocalPath
        ?? (Uri.TryCreate(AccessUrl, UriKind.Absolute, out var url) && url.IsFile ? url.LocalPath : null);

    public bool CanAddToLibrary => FilePath is { } path && File.Exists(path)
        && Views.Dialogs.AddToLibraryWindow.Supports(path);

    [RelayCommand]
    private void Open()
    {
        var target = LocalPath ?? AccessUrl;
        if (string.IsNullOrWhiteSpace(target)) return;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch
        {
            // Best-effort; swallow so the chat view stays usable.
        }
    }

    [RelayCommand]
    private void RevealInFolder()
    {
        if (string.IsNullOrWhiteSpace(LocalPath)) return;
        Sovrant.Desktop.Adapters.FileReveal.Reveal(LocalPath); // best effort
    }
}
