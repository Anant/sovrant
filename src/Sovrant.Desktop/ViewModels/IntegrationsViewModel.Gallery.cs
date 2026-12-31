using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

// Commands for the Gallery tab.
public partial class IntegrationsViewModel
{
    // ── Gallery commands ─────────────────────────────────────────────────────
    [RelayCommand]
    private void SelectCatalogEntry(CatalogEntryViewModel entry)
    {
        var groupName = entry.GroupName;
        if (groupName is not null)
        {
            SelectedGroupVariants = CatalogEntries.Where(e => e.GroupName == groupName).ToList();
            SelectedGroupTabIndex = 0;
            SelectedCatalogEntry = SelectedGroupVariants[0];
        }
        else
        {
            SelectedGroupVariants = null;
            SelectedGroupTabIndex = 0;
            SelectedCatalogEntry = entry;
        }
        GalleryApiKey = string.Empty;
        GalleryUrl = string.Empty;
        GalleryClientId = string.Empty;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void SelectGroupTab(string tabIndexStr)
    {
        if (!int.TryParse(tabIndexStr, out var idx) || SelectedGroupVariants is null || idx >= SelectedGroupVariants.Count) return;
        SelectedGroupTabIndex = idx;
        SelectedCatalogEntry = SelectedGroupVariants[idx];
        GalleryApiKey = string.Empty;
        GalleryUrl = string.Empty;
        GalleryClientId = string.Empty;
    }

    [RelayCommand]
    private async Task ConnectFromGalleryAsync()
    {
        var entry = SelectedCatalogEntry;
        if (entry is null || entry.Kind == IntegrationKind.LlmProvider) return;

        if (entry.NeedsApiKey && string.IsNullOrWhiteSpace(GalleryApiKey))
        {
            StatusMessage = $"{entry.ApiKeyLabel} is required.";
            return;
        }
        if (entry.NeedsEndpoint && string.IsNullOrWhiteSpace(GalleryUrl))
        {
            StatusMessage = $"{entry.EndpointLabel} is required.";
            return;
        }

        IsGalleryConnecting = true;
        StatusMessage = string.Empty;
        try
        {
            var config = BuildConfig(entry, GalleryApiKey.Trim(), GalleryUrl.Trim());
            await _serverStore.UpsertAsync(entry.Id, config).ConfigureAwait(true);
            await ConnectAndRefreshAsync(entry.Id, config).ConfigureAwait(true);
            ActiveTab = "connected";
            SelectedServer = FilteredServers.FirstOrDefault(s => s.Name == entry.Id);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed: {ex.Message}";
        }
        finally
        {
            IsGalleryConnecting = false;
        }
    }

    [RelayCommand]
    private async Task ConnectWithOAuthAsync()
    {
        var entry = SelectedCatalogEntry;
        if (entry is null || entry.Kind == IntegrationKind.LlmProvider) return;

        if (string.IsNullOrWhiteSpace(GalleryClientId))
        {
            StatusMessage = "OAuth Client ID is required.";
            return;
        }

        IsGalleryConnecting = true;
        IsOAuthWaiting = false;
        StatusMessage = string.Empty;

        try
        {
            var config = BuildOAuthConfig(entry, GalleryClientId.Trim(), GalleryUrl.Trim());
            await _serverStore.UpsertAsync(entry.Id, config).ConfigureAwait(true);

            await using var callbackListener = McpOAuthCallbackListener.Start();

            var authUrl = await _oauthService.GenerateAuthorizationUrlAsync(
                entry.Id, callbackListener.RedirectUri).ConfigureAwait(true);

            Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

            IsOAuthWaiting = true;
            StatusMessage = "Browser opened. Waiting for authorization...";

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            var (code, state) = await callbackListener.WaitForCallbackAsync(cts.Token).ConfigureAwait(true);

            await _oauthService.ExchangeCodeAsync(state, code).ConfigureAwait(true);

            ActiveTab = "connected";
            await LoadServersAsync().ConfigureAwait(true);
            SelectedServer = FilteredServers.FirstOrDefault(s => s.Name == entry.Id);
            StatusMessage = $"Connected to '{entry.Name}' via OAuth.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Authorization timed out. Please try again.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"OAuth failed: {ex.Message}";
        }
        finally
        {
            IsGalleryConnecting = false;
            IsOAuthWaiting = false;
        }
    }

    private static McpServerConfig BuildOAuthConfig(CatalogEntryViewModel entry, string clientId, string endpointOverride)
    {
        var urlStr = !string.IsNullOrEmpty(entry.EndpointTemplate) ? entry.EndpointTemplate : endpointOverride;
        Uri.TryCreate(urlStr, UriKind.Absolute, out var url);

        var oauthConfig = new McpOAuthConfig
        {
            ClientId = clientId,
            AuthorizationUrl = entry.OAuthAuthorizationUrl,
            TokenUrl = entry.OAuthTokenUrl,
            Scopes = (IReadOnlyList<string>?)entry.OAuthScopes ?? [],
        };

        return new McpServerConfig { Url = url, OAuthConfig = oauthConfig };
    }

    private static McpServerConfig BuildConfig(CatalogEntryViewModel entry, string apiKey, string endpoint)
    {
        if (entry.Kind == IntegrationKind.McpStdio)
        {
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(entry.ApiKeyEnvVar) && !string.IsNullOrEmpty(apiKey))
                env[entry.ApiKeyEnvVar] = apiKey;

            var args = (entry.DefaultArgs ?? (IReadOnlyList<string>)[])
                .Select(a => a
                    .Replace("{ENDPOINT}", endpoint, StringComparison.Ordinal)
                    .Replace("{API_KEY}", apiKey, StringComparison.Ordinal))
                .ToArray();

            return new McpServerConfig { Command = entry.DefaultCommand ?? string.Empty, Args = args, Env = env };
        }
        else
        {
            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(entry.ApiKeyHeader) && !string.IsNullOrEmpty(apiKey))
                headers[entry.ApiKeyHeader] = entry.ApiKeyHeader == "Authorization"
                    ? $"Bearer {apiKey}"
                    : apiKey;

            var urlStr = !string.IsNullOrEmpty(entry.EndpointTemplate)
                ? entry.EndpointTemplate.Replace("{API_KEY}", apiKey, StringComparison.Ordinal)
                : endpoint;

            Uri.TryCreate(urlStr, UriKind.Absolute, out var url);
            return new McpServerConfig { Url = url, Headers = headers };
        }
    }
}
