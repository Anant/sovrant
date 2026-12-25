using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Governance;

/// <summary>
/// Configuration for the governance monitor, persisted to the
/// <see cref="IWorkspaceSettingsStore"/> global row. The legacy
/// <c>governance.json</c> file is no longer read at runtime — Phase 88-F's
/// <c>LegacyConfigMigrator</c> imports any existing file into the DB on
/// first boot and renames it to <c>.bak</c>.
/// </summary>
public sealed class GovernanceConfig
{
    [JsonPropertyName("governance_level")]
    public string GovernanceLevelName { get; set; } = "standard";

    [JsonPropertyName("blocked_commands")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> BlockedCommands { get; } = [];

    /// <summary>Command rules an admin added.</summary>
    [JsonPropertyName("command_rules")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<CommandRule> CommandRules { get; } = [];

    /// <summary>Ids of the built-in command rules an admin switched off (see <see cref="Governance.CommandRules.BuiltIn"/>).</summary>
    [JsonPropertyName("disabled_command_rules")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> DisabledCommandRules { get; } = [];

    /// <summary>How commands start that never ask for approval. Deny and "ask each time" rules win over it.</summary>
    [JsonPropertyName("always_allowed_commands")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> AlwaysAllowedCommands { get; } = [];

    /// <summary>The only places Sovrant's tools may use. Empty means anywhere. See <see cref="FolderRules"/>.</summary>
    [JsonPropertyName("allowed_locations")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> AllowedLocations { get; } = [];

    /// <summary>Places Sovrant's tools may never use, also inside an allowed one.</summary>
    [JsonPropertyName("blocked_locations")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> BlockedLocations { get; } = [];

    /// <summary>Switches the two lists above off without losing them.</summary>
    [JsonPropertyName("folder_limit_off")]
    public bool FolderLimitOff { get; set; }

    /// <summary>Whether <see cref="AllowedLocations"/> and <see cref="BlockedLocations"/> are applied.</summary>
    [JsonIgnore]
    public bool HasFolderLimit => !FolderLimitOff && (AllowedLocations.Count > 0 || BlockedLocations.Count > 0);

    /// <summary>System folders an admin allowed, which are refused otherwise.</summary>
    [JsonPropertyName("allowed_system_folders")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> AllowedSystemFolders { get; } = [];

    /// <summary>
    /// Who works in which code folder on a shared server (Phase 167). The code folders themselves are
    /// <see cref="AllowedLocations"/>. Null when whoever saves does not edit it, so it is left as stored.
    /// </summary>
    [JsonPropertyName("code_folder_use")]
    public Folders.CodeFolderUse? CodeFolderUse { get; set; }

    [JsonPropertyName("protected_files")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> ProtectedFiles { get; } = [];

    [JsonPropertyName("secret_patterns")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Collection<string> SecretPatterns { get; } = [];

    [JsonPropertyName("audit_log")]
    public bool AuditLog { get; set; } = true;

    /// <summary>
    /// Whether members (non-admins) may use file and shell tools on a shared Web server.
    /// Off by default: those tools run as the server's account with no path limits (Phase 145 stopgap).
    /// </summary>
    [JsonPropertyName("member_file_tools")]
    public bool MemberFileTools { get; set; }

    /// <summary>
    /// Whether file and shell tools may run on a hosted server (Web, Server) at all — admins included.
    /// Off by default: they would run on the server itself, as its account. Phase 145 Part D.
    /// </summary>
    [JsonPropertyName("host_file_tools")]
    public bool HostFileTools { get; set; }

    /// <summary>Parses the configured governance level.</summary>
    [JsonIgnore]
    public GovernanceLevel Level =>
        Enum.TryParse<GovernanceLevel>(GovernanceLevelName, ignoreCase: true, out var level)
            ? level
            : GovernanceLevel.Standard;

    /// <summary>
    /// Resolves config in env &gt; <see cref="IWorkspaceSettingsStore"/> &gt;
    /// defaults order. A null store yields defaults (overridable by env vars).
    /// </summary>
    public static GovernanceConfig Load(IWorkspaceSettingsStore? settings)
    {
        var config = new GovernanceConfig();

        config.GovernanceLevelName = WorkspaceSettingsResolver.ResolveString(
            settings, WorkspaceSettingsKeys.GovernanceLevel,
            "SOVRANT_GOVERNANCE_LEVEL", fallback: config.GovernanceLevelName)
            ?? config.GovernanceLevelName;

        config.AuditLog = WorkspaceSettingsResolver.ResolveBool(
            settings, WorkspaceSettingsKeys.GovernanceAuditLog,
            "SOVRANT_GOVERNANCE_AUDIT_LOG", fallback: config.AuditLog);

        config.HostFileTools = WorkspaceSettingsResolver.ResolveBool(
            settings, WorkspaceSettingsKeys.GovernanceHostFileTools,
            "SOVRANT_GOVERNANCE_HOST_FILE_TOOLS", fallback: config.HostFileTools);

        config.MemberFileTools = WorkspaceSettingsResolver.ResolveBool(
            settings, WorkspaceSettingsKeys.GovernanceMemberFileTools,
            "SOVRANT_GOVERNANCE_MEMBER_FILE_TOOLS", fallback: config.MemberFileTools);

        ReplaceList(config.BlockedCommands, WorkspaceSettingsResolver.ResolveStringList(
            settings, WorkspaceSettingsKeys.GovernanceBlockedCommands,
            "SOVRANT_GOVERNANCE_BLOCKED_COMMANDS", fallback: config.BlockedCommands));

        ReplaceList(config.CommandRules, WorkspaceSettingsResolver.ReadStoredList<CommandRule>(
            settings, WorkspaceSettingsKeys.GovernanceCommandRules));
        ReplaceList(config.DisabledCommandRules, WorkspaceSettingsResolver.ReadStoredList<string>(
            settings, WorkspaceSettingsKeys.GovernanceDisabledCommandRules));
        ReplaceList(config.AlwaysAllowedCommands, WorkspaceSettingsResolver.ReadStoredList<string>(
            settings, WorkspaceSettingsKeys.GovernanceAlwaysAllowedCommands));

        ReplaceList(config.AllowedLocations, WorkspaceSettingsResolver.ReadStoredList<string>(
            settings, WorkspaceSettingsKeys.GovernanceAllowedLocations));
        ReplaceList(config.BlockedLocations, WorkspaceSettingsResolver.ReadStoredList<string>(
            settings, WorkspaceSettingsKeys.GovernanceBlockedLocations));
        config.FolderLimitOff = WorkspaceSettingsResolver.ResolveBool(
            settings, WorkspaceSettingsKeys.GovernanceFolderLimitOff,
            "SOVRANT_GOVERNANCE_FOLDER_LIMIT_OFF", fallback: false);
        ReplaceList(config.AllowedSystemFolders, WorkspaceSettingsResolver.ReadStoredList<string>(
            settings, WorkspaceSettingsKeys.GovernanceAllowedSystemFolders));

        config.CodeFolderUse = WorkspaceSettingsResolver.ReadStoredObject<Folders.CodeFolderUse>(
            settings, WorkspaceSettingsKeys.GovernanceCodeFolderUse);

        ReplaceList(config.ProtectedFiles, WorkspaceSettingsResolver.ResolveStringList(
            settings, WorkspaceSettingsKeys.GovernanceProtectedFiles,
            "SOVRANT_GOVERNANCE_PROTECTED_FILES", fallback: config.ProtectedFiles));

        ReplaceList(config.SecretPatterns, WorkspaceSettingsResolver.ResolveStringList(
            settings, WorkspaceSettingsKeys.GovernanceSecretPatterns,
            "SOVRANT_GOVERNANCE_SECRET_PATTERNS", fallback: config.SecretPatterns));

        return config;
    }

    /// <summary>
    /// Persists this config's governance fields to the global
    /// <see cref="IWorkspaceSettingsStore"/> row. Lists are JSON-encoded.
    /// </summary>
    public async Task SaveToStoreAsync(IWorkspaceSettingsStore store, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        Validate();
        var ws = WorkspaceSettingsKeys.GlobalWorkspaceId;
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceLevel,
            GovernanceLevelName, ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceAuditLog,
            AuditLog ? "true" : "false", ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceMemberFileTools,
            MemberFileTools ? "true" : "false", ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceHostFileTools,
            HostFileTools ? "true" : "false", ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceBlockedCommands,
            JsonSerializer.Serialize(BlockedCommands), ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceCommandRules,
            JsonSerializer.Serialize(CommandRules), ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceDisabledCommandRules,
            JsonSerializer.Serialize(DisabledCommandRules), ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceAlwaysAllowedCommands,
            JsonSerializer.Serialize(AlwaysAllowedCommands), ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceAllowedLocations,
            JsonSerializer.Serialize(AllowedLocations), ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceBlockedLocations,
            JsonSerializer.Serialize(BlockedLocations), ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceFolderLimitOff,
            FolderLimitOff ? "true" : "false", ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceAllowedSystemFolders,
            JsonSerializer.Serialize(AllowedSystemFolders), ct).ConfigureAwait(false);
        if (CodeFolderUse is not null)
        {
            await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceCodeFolderUse,
                JsonSerializer.Serialize(CodeFolderUse), ct).ConfigureAwait(false);
        }

        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceProtectedFiles,
            JsonSerializer.Serialize(ProtectedFiles), ct).ConfigureAwait(false);
        await store.SetAsync(ws, WorkspaceSettingsKeys.GovernanceSecretPatterns,
            JsonSerializer.Serialize(SecretPatterns), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Throws <see cref="ArgumentException"/> if the config has fields the runtime
    /// cannot honour: an unrecognised governance level or a non-compiling secret regex.
    /// Settings UIs call this on save so a bad value never reaches the DB.
    /// </summary>
    public void Validate()
    {
        if (!Enum.TryParse<GovernanceLevel>(GovernanceLevelName, ignoreCase: true, out _))
            throw new ArgumentException(
                $"GovernanceLevelName must be a valid {nameof(GovernanceLevel)}; got '{GovernanceLevelName}'.",
                nameof(GovernanceLevelName));

        foreach (var rule in CommandRules)
        {
            if (rule.GetProblem() is { } problem)
                throw new ArgumentException(problem, nameof(CommandRules));
        }

        foreach (var command in AlwaysAllowedCommands)
        {
            if (Permissions.RememberableCommand.GetPrefixProblem(command) is { } problem)
                throw new ArgumentException(problem, nameof(AlwaysAllowedCommands));
        }

        foreach (var location in AllowedLocations.Concat(BlockedLocations))
        {
            if (FolderRules.GetLocationProblem(location) is { } problem)
                throw new ArgumentException(problem, nameof(AllowedLocations));
        }

        foreach (var folder in AllowedSystemFolders)
        {
            if (FolderRules.GetSystemFolderProblem(folder) is { } problem)
                throw new ArgumentException(problem, nameof(AllowedSystemFolders));
        }

        foreach (var pattern in SecretPatterns)
        {
            try
            {
                _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException(
                    $"Secret pattern '{pattern}' is not a valid regex: {ex.Message}",
                    nameof(SecretPatterns), ex);
            }
        }
    }

    private static void ReplaceList<T>(Collection<T> target, IReadOnlyList<T> source)
    {
        if (ReferenceEquals(target, source)) return;
        target.Clear();
        foreach (var item in source)
            target.Add(item);
    }
}
