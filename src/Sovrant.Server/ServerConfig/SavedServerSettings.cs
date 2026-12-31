using Sovrant.Runtime.Config;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.ServerConfig;

/// <summary>
/// Keeps what an admin set with <c>PUT /v1/config</c> across restarts. A saved value wins over the
/// environment and the settings file, because it was set deliberately on this server.
/// </summary>
internal static class SavedServerSettings
{
    private const string Model = "server.model";
    private const string BaseUrl = "server.base_url";
    private const string Mode = "server.permission_mode";
    private const string Provider = "server.provider";

    public static async Task SaveAsync(IWorkspaceSettingsStore store, string? model, string? baseUrl, PermissionMode? mode, string? provider, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (Model, model), (BaseUrl, baseUrl), (Mode, mode?.ToString()), (Provider, provider) })
        {
            if (value is not null)
                await store.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, key, value, ct).ConfigureAwait(false);
        }
    }

    public static async Task ApplyAsync(IWorkspaceSettingsStore store, MutableServerConfig server, SovrantConfig config)
    {
        if (await store.GetGlobalAsync(Model).ConfigureAwait(false) is { Length: > 0 } model)
            server.Model = config.Model = model;
        if (await store.GetGlobalAsync(BaseUrl).ConfigureAwait(false) is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var address))
        {
            server.LlmBaseUrl = url;
            config.BaseUrl = address;
        }
        if (Enum.TryParse<PermissionMode>(await store.GetGlobalAsync(Mode).ConfigureAwait(false), ignoreCase: true, out var mode))
            server.PermissionMode = mode;
        if (await store.GetGlobalAsync(Provider).ConfigureAwait(false) is { Length: > 0 } provider)
            server.PinnedProvider = provider;
    }
}
