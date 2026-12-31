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

// Commands for the Connected tab, including environment variables.
public partial class IntegrationsViewModel
{
    // ── Connected tab commands ────────────────────────────────────────────────
    private async Task ConnectAndRefreshAsync(string name, McpServerConfig config)
    {
        StatusMessage = $"Connecting to '{name}'…";
        try
        {
            await _registrar.ReconnectServerAsync(name, config).ConfigureAwait(true);
            var toolCount = _clientRegistry.ToolToServer.Count(kvp => kvp.Value == name);
            StatusMessage = $"Connected to '{name}' ({toolCount} tool{(toolCount == 1 ? "" : "s")}).";
            await LoadServersAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Phase 139: the friendly sentence, not the raw exception (that goes to the log).
            StatusMessage = _mcpStatus?.Get(name)?.Message is { Length: > 0 } friendly ? friendly : $"Failed to connect to '{name}': {ex.Message}";
            await LoadServersAsync().ConfigureAwait(true);
        }
        // Show what was just added: its detail, with the connection result and what to do next.
        if (FilteredServers.FirstOrDefault(s => s.Name == name) is { } added)
            SelectedServer = added;
        if (_activeContext is not null)
            await _activeContext.RefreshMcpServersAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private Task Refresh() => LoadServersAsync();

    [RelayCommand]
    private void SelectServer(McpServerItem server) => SelectedServer = server;

    [RelayCommand]
    private Task AddServer() => AddMode switch
    {
        "http" => AddHttpServerAsync(),
        "json" => AddFromJsonAsync(),
        _ => AddStdioServerAsync(),
    };

    private async Task AddStdioServerAsync()
    {
        var name = NewServerName.Trim();
        var command = NewServerCommand.Trim();
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(command))
        {
            StatusMessage = "Name and command are required.";
            return;
        }
        if (await _serverStore.GetAsync(name).ConfigureAwait(true) is not null)
        {
            StatusMessage = $"Server '{name}' already exists.";
            return;
        }
        try
        {
            var args = string.IsNullOrWhiteSpace(NewServerArgs)
                ? []
                : NewServerArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var env = ParseEnvVarLines(NewServerEnvVars);
            var config = new McpServerConfig { Command = command, Args = args, Env = env };
            await _serverStore.UpsertAsync(name, config).ConfigureAwait(true);
            await PropagateToSelectedWorkspacesAsync([name]).ConfigureAwait(true);
            ResetAddForm();
            await ConnectAndRefreshAsync(name, config).ConfigureAwait(true);
        }
        catch (Exception ex) { StatusMessage = $"Failed to add server: {ex.Message}"; }
    }

    private async Task AddHttpServerAsync()
    {
        var name = NewServerName.Trim();
        var urlText = NewServerUrl.Trim();
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(urlText))
        {
            StatusMessage = "Name and URL are required.";
            return;
        }
        if (!Uri.TryCreate(urlText, UriKind.Absolute, out var url) || (url.Scheme != "http" && url.Scheme != "https"))
        {
            StatusMessage = "URL must be an absolute http(s) URL.";
            return;
        }
        if (await _serverStore.GetAsync(name).ConfigureAwait(true) is not null)
        {
            StatusMessage = $"Server '{name}' already exists.";
            return;
        }
        try
        {
            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(NewServerHeadersJson))
            {
                var parsed = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(NewServerHeadersJson);
                if (parsed is not null)
                    foreach (var kv in parsed) headers[kv.Key] = kv.Value;
            }
            if (!string.IsNullOrWhiteSpace(NewServerBearer))
                headers["Authorization"] = $"Bearer {NewServerBearer.Trim()}";

            var config = new McpServerConfig { Url = url, Headers = headers };
            await _serverStore.UpsertAsync(name, config).ConfigureAwait(true);
            await PropagateToSelectedWorkspacesAsync([name]).ConfigureAwait(true);
            ResetAddForm();
            await ConnectAndRefreshAsync(name, config).ConfigureAwait(true);
        }
        catch (Exception ex) { StatusMessage = $"Failed to add server: {ex.Message}"; }
    }

    private async Task AddFromJsonAsync()
    {
        if (string.IsNullOrWhiteSpace(NewServerJson)) { StatusMessage = "Paste a JSON config first."; return; }
        try
        {
            var entries = McpJsonParser.Parse(NewServerJson);
            if (entries.Count == 0) { StatusMessage = "No valid mcpServers entries found."; return; }
            foreach (var (name, config) in entries)
                await _serverStore.UpsertAsync(name, config).ConfigureAwait(true);
            await PropagateToSelectedWorkspacesAsync(entries.Keys).ConfigureAwait(true);
            var names = string.Join(", ", entries.Keys.Select(n => $"'{n}'"));
            var envCount = entries.Values.Sum(c => c.Env.Count);
            ResetAddForm();
            foreach (var (name, config) in entries)
                await ConnectAndRefreshAsync(name, config).ConfigureAwait(true);
            StatusMessage = envCount > 0
                ? $"Imported: {names} ({envCount} env var{(envCount == 1 ? "" : "s")})."
                : $"Imported: {names}.";
        }
        catch (Exception ex) { StatusMessage = $"Failed to add server: {ex.Message}"; }
    }

    private async Task PropagateToSelectedWorkspacesAsync(IEnumerable<string> serverNames)
    {
        if (_wsSettings is null) return;
        var selected = AddWorkspaceToggles.Where(t => t.IsSelected).Select(t => t.WorkspaceId).ToList();
        if (selected.Count == 0) return;
        foreach (var name in serverNames)
        {
            var entry = await _serverStore.GetEntryAsync(name).ConfigureAwait(true);
            if (entry is null) continue;
            foreach (var wsId in selected)
            {
                if (wsId == PersonalDefaultSetId)
                {
                    var setRaw = await _wsSettings.GetGlobalAsync(WorkspaceSettingsKeys.PersonalDefaultMcpServerIds).ConfigureAwait(true);
                    var set = new HashSet<string>(
                        (setRaw ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                        StringComparer.Ordinal) { entry.Id };
                    await _wsSettings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.PersonalDefaultMcpServerIds, string.Join(',', set)).ConfigureAwait(true);
                    continue;
                }
                var raw = await _wsSettings.GetAsync(wsId, WorkspaceSettingsKeys.EnabledMcpServerIds).ConfigureAwait(true);
                var ids = new HashSet<string>(
                    (raw ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    StringComparer.Ordinal);
                ids.Add(entry.Id);
                await _wsSettings.SetAsync(wsId, WorkspaceSettingsKeys.EnabledMcpServerIds, string.Join(',', ids)).ConfigureAwait(true);
            }
        }
        foreach (var t in AddWorkspaceToggles)
            t.IsSelected = false;
    }

    private void ResetAddForm()
    {
        NewServerName = NewServerCommand = NewServerArgs = NewServerUrl = NewServerBearer = NewServerHeadersJson = NewServerJson = NewServerEnvVars = string.Empty;
    }

    [RelayCommand]
    private async Task RemoveServerAsync(McpServerItem server)
    {
        try
        {
            await _serverStore.DeleteAsync(server.Name).ConfigureAwait(true);
            _registrar.ForgetServer(server.Name);
            _allServers.RemoveAll(s => s.Name == server.Name);
            TotalCount = _allServers.Count;
            if (SelectedServer == server) SelectedServer = null;
            ApplyFilter();
            StatusMessage = $"Server '{server.Name}' removed. Restart to disconnect.";
        }
        catch (Exception ex) { StatusMessage = $"Failed to remove server: {ex.Message}"; }
        if (_activeContext is not null)
            await _activeContext.RefreshMcpServersAsync().ConfigureAwait(true);
    }

    private async Task LoadServersAsync()
    {
        _allServers.Clear();
        var servers = await _serverStore.GetAllAsync().ConfigureAwait(true);

        var toolsByServer = _clientRegistry.ToolToServer
            .GroupBy(kv => kv.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.Ordinal);

        foreach (var (name, server) in servers.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase))
        {
            var isConnected = _clientRegistry.Clients.ContainsKey(name);
            var tools = toolsByServer.TryGetValue(name, out var t) ? t : [];
            var item = new McpServerItem
            {
                Name = name,
                Command = server.Command,
                ArgsSummary = server.Args.Count > 0 ? string.Join(" ", server.Args) : "",
                Url = server.Url?.ToString() ?? string.Empty,
                Transport = server.Url is not null ? "http" : "stdio",
                HasOAuth = server.OAuthConfig is not null,
                IsConnected = isConnected,
                Status = _mcpStatus?.Get(name),
                ToolCount = tools.Count,
                EnvVars = server.Env.ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.Ordinal),
                Headers = server.Headers.ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.Ordinal),
            };
            foreach (var toolName in tools) item.ToolNames.Add(toolName);
            item.Markdown = BuildServerMarkdown(item);
            _allServers.Add(item);
        }

        TotalCount = _allServers.Count;
        ApplyFilter();

        // Refresh "already connected" state on all entries
        foreach (var entry in CatalogEntries)
            entry.IsAlreadyConnected = _clientRegistry.Clients.ContainsKey(entry.Id);

        // For grouped display entries, show connected if any variant is connected
        foreach (var displayEntry in GalleryDisplayEntries)
        {
            if (displayEntry.GroupName is not null)
            {
                displayEntry.IsAlreadyConnected = CatalogEntries
                    .Where(e => e.GroupName == displayEntry.GroupName)
                    .Any(e => _clientRegistry.Clients.ContainsKey(e.Id));
            }
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        FilteredServers.Clear();
        var query = SearchText.Trim();
        foreach (var server in _allServers)
        {
            if (query.Length > 0
                && !server.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !server.Command.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            FilteredServers.Add(server);
        }
    }

    partial void OnSelectedServerChanged(McpServerItem? value)
    {
        if (value is not null)
        {
            IsAddOpen = false;
            _ = LoadTrustRulesAsync(value);
        }
        RefreshDrawerState();
    }

    // ── Env var editing commands ──────────────────────────────────────────────
    [RelayCommand]
    private void StartEditEnv()
    {
        var server = SelectedServer;
        if (server is null) return;
        server.EnvEditRows.Clear();
        foreach (var (k, v) in server.EnvVars)
            server.EnvEditRows.Add(new EnvVarRowViewModel { Key = k, Value = v });
        server.EnvStatus = string.Empty;
        server.EnvEditing = true;
    }

    [RelayCommand]
    private void AddEnvRow()
    {
        SelectedServer?.EnvEditRows.Add(new EnvVarRowViewModel());
    }

    [RelayCommand]
    private void RemoveEnvRow(EnvVarRowViewModel row)
    {
        SelectedServer?.EnvEditRows.Remove(row);
    }

    [RelayCommand]
    private void CancelEditEnv()
    {
        var server = SelectedServer;
        if (server is null) return;
        server.EnvEditing = false;
        server.EnvEditRows.Clear();
        server.EnvStatus = string.Empty;
    }

    [RelayCommand]
    private async Task SaveEnvAsync()
    {
        var server = SelectedServer;
        if (server is null) return;
        try
        {
            var current = await _serverStore.GetAsync(server.Name).ConfigureAwait(true);
            if (current is null) { server.EnvStatus = "Server not found."; return; }
            var newEnv = server.EnvEditRows
                .Where(r => !string.IsNullOrWhiteSpace(r.Key))
                .ToDictionary(r => r.Key.Trim(), r => r.Value, StringComparer.Ordinal);
            var updated = new McpServerConfig
            {
                Command = current.Command,
                Args = current.Args,
                Url = current.Url,
                Headers = current.Headers,
                OAuthConfig = current.OAuthConfig,
                Env = newEnv,
            };
            await _serverStore.UpsertAsync(server.Name, updated).ConfigureAwait(true);
            var savedCount = newEnv.Count;
            var serverName = server.Name;
            await LoadServersAsync().ConfigureAwait(true);
            SelectedServer = FilteredServers.FirstOrDefault(s => s.Name == serverName);
            if (SelectedServer is not null)
                SelectedServer.EnvStatus = $"Saved {savedCount} variable{(savedCount == 1 ? "" : "s")}.";
        }
        catch (Exception ex) { server.EnvStatus = $"Failed: {ex.Message}"; }
    }

    private async Task LoadTrustRulesAsync(McpServerItem server)
    {
        if (_workspaceId is null) return;
        var rules = await _trustRuleStore.GetRulesAsync(_workspaceId, server.Name).ConfigureAwait(true);
        server.TrustRules.Clear();
        foreach (var r in rules)
        {
            var ruleId = r.RuleId;
            server.TrustRules.Add(new TrustRuleViewModel
            {
                RuleId = ruleId,
                ToolPattern = r.ToolPattern,
                Action = r.Action.ToString(),
                Reason = r.Reason,
                RemoveCommand = new RelayCommand(() => _ = RemoveTrustRuleByIdAsync(ruleId, server)),
            });
        }
    }

    private async Task RemoveTrustRuleByIdAsync(string ruleId, McpServerItem server)
    {
        if (_workspaceId is null) return;
        await _trustRuleStore.DeleteAsync(ruleId, _workspaceId).ConfigureAwait(true);
        StatusMessage = "Rule removed.";
        await LoadTrustRulesAsync(server).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task AddTrustRule()
    {
        var server = SelectedServer;
        if (server is null || string.IsNullOrWhiteSpace(NewRulePattern) || _workspaceId is null)
        {
            StatusMessage = "Tool pattern is required.";
            return;
        }
        if (!Enum.TryParse<McpTrustAction>(NewRuleAction, out var action))
        {
            StatusMessage = "Invalid action.";
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var rule = new McpTrustRule(
            RuleId: Guid.NewGuid().ToString("N"),
            WorkspaceId: _workspaceId,
            ServerName: server.Name,
            ToolPattern: NewRulePattern.Trim(),
            Action: action,
            Reason: string.IsNullOrWhiteSpace(NewRuleReason) ? null : NewRuleReason.Trim(),
            CreatedAt: now,
            UpdatedAt: now);
        await _trustRuleStore.UpsertAsync(rule).ConfigureAwait(true);
        NewRulePattern = string.Empty;
        NewRuleReason = string.Empty;
        StatusMessage = "Rule added.";
        await LoadTrustRulesAsync(server).ConfigureAwait(true);
    }

    private static string BuildServerMarkdown(McpServerItem server)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# {server.Name}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"**Status:** {(server.IsConnected ? "Connected" : server.IsUnavailable ? "Unavailable" : "Not Connected")}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"**Transport:** {server.Transport}");
        sb.AppendLine();

        if (server.Transport == "http")
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"**URL:** {server.Url}");
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"**Command:** {server.Command}");
            sb.AppendLine();
            if (!string.IsNullOrEmpty(server.ArgsSummary))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"**Args:** {server.ArgsSummary}");
                sb.AppendLine();
            }
        }

        if (server.HasOAuth) { sb.AppendLine("**Authentication:** OAuth 2.0 configured"); sb.AppendLine(); }

        if (server.Headers.Count > 0)
        {
            sb.AppendLine("## Headers"); sb.AppendLine();
            sb.AppendLine("| Header | Value |"); sb.AppendLine("|--------|-------|");
            foreach (var (key, value) in server.Headers.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {key} | {(IsSensitiveKey(key) ? Mask(value) : value)} |");
            sb.AppendLine();
        }

        if (server.EnvVars.Count > 0)
        {
            sb.AppendLine("## Environment Variables"); sb.AppendLine();
            sb.AppendLine("| Variable | Value |"); sb.AppendLine("|----------|-------|");
            foreach (var (key, value) in server.EnvVars.OrderBy(kvp => kvp.Key, StringComparer.OrdinalIgnoreCase))
                sb.AppendLine(CultureInfo.InvariantCulture, $"| {key} | {(IsSensitiveKey(key) ? "--------" : value)} |");
            sb.AppendLine();
        }

        sb.AppendLine("---"); sb.AppendLine();
        if (server.ToolNames.Count > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"**Tools ({server.ToolCount}):** {string.Join(", ", server.ToolNames)}");
        else if (server.IsConnected)
            sb.AppendLine("**Tools:** Connected — server reported no tools.");
        else
            sb.AppendLine("**Tools:** Server not connected");

        return sb.ToString();
    }

    private static Dictionary<string, string> ParseEnvVarLines(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (!string.IsNullOrEmpty(key))
                result[key] = value;
        }
        return result;
    }

    private static bool IsSensitiveKey(string key) =>
        key.Contains("KEY", StringComparison.OrdinalIgnoreCase)
        || key.Contains("SECRET", StringComparison.OrdinalIgnoreCase)
        || key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase)
        || key.Contains("AUTH", StringComparison.OrdinalIgnoreCase);

    private static string Mask(string value) =>
        value.Length > 6 ? string.Concat(value.AsSpan(0, 4), "****") : "****";
}
