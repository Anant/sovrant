using System.Text.Json;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Governance;

/// <summary><see cref="IGovernanceAdmin"/> over this app's own settings.</summary>
public sealed class GovernanceAdmin(
    IWorkspaceSettingsStore settings, LiveSettingsRegistry live, IRememberedApprovalService? approvals = null) : IGovernanceAdmin, IDisposable
{
    private static readonly (string Name, string Key)[] s_lockable =
    [
        ("level", WorkspaceSettingsKeys.GovernanceLevel),
        ("audit_log", WorkspaceSettingsKeys.GovernanceAuditLog),
        ("host_file_tools", WorkspaceSettingsKeys.GovernanceHostFileTools),
        ("member_file_tools", WorkspaceSettingsKeys.GovernanceMemberFileTools),
        ("blocked_commands", WorkspaceSettingsKeys.GovernanceBlockedCommands),
        ("protected_files", WorkspaceSettingsKeys.GovernanceProtectedFiles),
        ("secret_patterns", WorkspaceSettingsKeys.GovernanceSecretPatterns),
    ];

    private readonly SemaphoreSlim _saving = new(1, 1);

    public async Task<GovernanceSettings> GetAsync(CancellationToken ct = default)
    {
        var config = GovernanceConfig.Load(settings);
        var engine = await settings.GetGlobalAsync(WorkspaceSettingsKeys.AgentEngine, ct).ConfigureAwait(false);
        var views = await settings.GetGlobalAsync(WorkspaceSettingsKeys.IntegrationViews, ct).ConfigureAwait(false);
        var agUi = await settings.GetGlobalAsync(WorkspaceSettingsKeys.AgUiEnabled, ct).ConfigureAwait(false);

        return new GovernanceSettings
        {
            Engine = engine == AgentEngines.Microsoft ? AgentEngines.Microsoft : AgentEngines.Sovrant,
            IntegrationViews = views is "off" or "always" ? views : "ask",
            AgUi = agUi == "true",
            Level = config.Level switch
            {
                GovernanceLevel.Minimal => "minimal",
                GovernanceLevel.Strict => "strict",
                _ => "standard",
            },
            AuditLog = config.AuditLog,
            HostFileTools = config.HostFileTools,
            MemberFileTools = config.MemberFileTools,
            BlockedCommands = [.. config.BlockedCommands],
            CommandRules = [.. config.CommandRules],
            DisabledCommandRules = [.. config.DisabledCommandRules],
            AlwaysAllowedCommands = [.. config.AlwaysAllowedCommands],
            AllowedLocations = [.. config.AllowedLocations],
            BlockedLocations = [.. config.BlockedLocations],
            FolderLimitOff = config.FolderLimitOff,
            AllowedSystemFolders = [.. config.AllowedSystemFolders],
            CodeFolderUse = config.CodeFolderUse,
            ProtectedFiles = [.. config.ProtectedFiles],
            SecretPatterns = [.. config.SecretPatterns],
            Locked = s_lockable
                .Select(s => (s.Name, Variable: EnvBackedSettings.LockedBy(s.Key)))
                .Where(s => s.Variable is not null)
                .ToDictionary(s => s.Name, s => s.Variable!, StringComparer.Ordinal),
            ActiveApprovals = approvals is null ? 0 : await approvals.CountCommandsAsync(ct).ConfigureAwait(false),
        };
    }

    public async Task<string?> SaveAsync(GovernanceChanges changes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);

        // The level's and switches' names match what the environment can set.
        var changed = JsonSerializer.SerializeToElement(changes);
        foreach (var (name, key) in s_lockable)
        {
            if (changed.GetProperty(name).ValueKind != JsonValueKind.Null && EnvBackedSettings.LockedBy(key) is { } variable)
                return $"This is set by {variable} on the server and can't be changed here.";
        }

        if (changes.Engine is { } engine && engine != AgentEngines.Sovrant && engine != AgentEngines.Microsoft)
            return $"Unknown engine '{engine}'.";
        if (changes.IntegrationViews is { } views && views is not ("off" or "ask" or "always"))
            return "integration_views is off, ask or always.";

        await _saving.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var config = Apply(GovernanceConfig.Load(settings), changes);
            try
            {
                config.Validate();
            }
            catch (ArgumentException ex)
            {
                // Without the "(Parameter 'x')" that .NET appends.
                var end = ex.Message.IndexOf(" (Parameter", StringComparison.Ordinal);
                return end < 0 ? ex.Message : ex.Message[..end];
            }

            async Task Write(string key, string? value)
            {
                if (value is not null)
                    await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, key, value, ct).ConfigureAwait(false);
            }

            static string? Flag(bool? value) => value is null ? null : value.Value ? "true" : "false";
            static string? Json<T>(T? value) where T : class => value is null ? null : JsonSerializer.Serialize(value);

            await Write(WorkspaceSettingsKeys.AgentEngine, changes.Engine).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.IntegrationViews, changes.IntegrationViews).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.AgUiEnabled, Flag(changes.AgUi)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceLevel, changes.Level).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceAuditLog, Flag(changes.AuditLog)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceHostFileTools, Flag(changes.HostFileTools)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceMemberFileTools, Flag(changes.MemberFileTools)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceBlockedCommands, Json(changes.BlockedCommands)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceCommandRules, Json(changes.CommandRules)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceDisabledCommandRules, Json(changes.DisabledCommandRules)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceAlwaysAllowedCommands, Json(changes.AlwaysAllowedCommands)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceAllowedLocations, Json(changes.AllowedLocations)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceBlockedLocations, Json(changes.BlockedLocations)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceFolderLimitOff, Flag(changes.FolderLimitOff)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceAllowedSystemFolders, Json(changes.AllowedSystemFolders)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceCodeFolderUse, Json(changes.CodeFolderUse)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceProtectedFiles, Json(changes.ProtectedFiles)).ConfigureAwait(false);
            await Write(WorkspaceSettingsKeys.GovernanceSecretPatterns, Json(changes.SecretPatterns)).ConfigureAwait(false);
        }
        finally
        {
            _saving.Release();
        }

        live.ReloadAll();
        return null;
    }

    public Task<CommandTestResult> TestCommandAsync(string command, CancellationToken ct = default) =>
        Task.FromResult(CommandRules.Test(GovernanceConfig.Load(settings), (command ?? string.Empty).Trim()));

    public Task<FolderCheck> TestPathAsync(string path, CancellationToken ct = default) =>
        Task.FromResult(FolderRules.Check(GovernanceConfig.Load(settings), (path ?? string.Empty).Trim()));

    public void Dispose() => _saving.Dispose();

    private static GovernanceConfig Apply(GovernanceConfig config, GovernanceChanges changes)
    {
        static void Replace<T>(ICollection<T> target, IReadOnlyList<T>? source)
        {
            if (source is null)
                return;
            target.Clear();
            foreach (var item in source)
                target.Add(item);
        }

        config.GovernanceLevelName = changes.Level ?? config.GovernanceLevelName;
        Replace(config.CommandRules, changes.CommandRules);
        Replace(config.AlwaysAllowedCommands, changes.AlwaysAllowedCommands);
        Replace(config.AllowedLocations, changes.AllowedLocations);
        Replace(config.BlockedLocations, changes.BlockedLocations);
        Replace(config.AllowedSystemFolders, changes.AllowedSystemFolders);
        Replace(config.SecretPatterns, changes.SecretPatterns);
        return config;
    }
}
