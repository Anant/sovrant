using System.Text.Json.Serialization;
using Sovrant.Runtime.Folders;

namespace Sovrant.Runtime.Governance;

/// <summary>Everything on the Governance page, as it applies now.</summary>
public sealed record GovernanceSettings
{
    [JsonPropertyName("engine")] public string Engine { get; init; } = string.Empty;
    [JsonPropertyName("integration_views")] public string IntegrationViews { get; init; } = "ask";
    [JsonPropertyName("ag_ui")] public bool AgUi { get; init; }
    [JsonPropertyName("level")] public string Level { get; init; } = "standard";
    [JsonPropertyName("audit_log")] public bool AuditLog { get; init; } = true;
    [JsonPropertyName("host_file_tools")] public bool HostFileTools { get; init; }
    [JsonPropertyName("member_file_tools")] public bool MemberFileTools { get; init; }
    [JsonPropertyName("blocked_commands")] public IReadOnlyList<string> BlockedCommands { get; init; } = [];
    [JsonPropertyName("command_rules")] public IReadOnlyList<CommandRule> CommandRules { get; init; } = [];
    [JsonPropertyName("disabled_command_rules")] public IReadOnlyList<string> DisabledCommandRules { get; init; } = [];
    [JsonPropertyName("always_allowed_commands")] public IReadOnlyList<string> AlwaysAllowedCommands { get; init; } = [];
    [JsonPropertyName("allowed_locations")] public IReadOnlyList<string> AllowedLocations { get; init; } = [];
    [JsonPropertyName("blocked_locations")] public IReadOnlyList<string> BlockedLocations { get; init; } = [];
    [JsonPropertyName("folder_limit_off")] public bool FolderLimitOff { get; init; }
    [JsonPropertyName("allowed_system_folders")] public IReadOnlyList<string> AllowedSystemFolders { get; init; } = [];
    [JsonPropertyName("code_folder_use")] public CodeFolderUse? CodeFolderUse { get; init; }
    [JsonPropertyName("protected_files")] public IReadOnlyList<string> ProtectedFiles { get; init; } = [];
    [JsonPropertyName("secret_patterns")] public IReadOnlyList<string> SecretPatterns { get; init; } = [];

    /// <summary>Settings the environment sets, which can't be changed here: the setting's name and the variable.</summary>
    [JsonPropertyName("locked")] public IReadOnlyDictionary<string, string> Locked { get; init; } = new Dictionary<string, string>();

    /// <summary>Commands people have allowed for a chat or an hour, still in force.</summary>
    [JsonPropertyName("active_approvals")] public int ActiveApprovals { get; init; }
}

/// <summary>A change to the Governance settings. Only what is set is saved, so two admins keep each other's changes.</summary>
public sealed record GovernanceChanges
{
    [JsonPropertyName("engine")] public string? Engine { get; init; }
    [JsonPropertyName("integration_views")] public string? IntegrationViews { get; init; }
    [JsonPropertyName("ag_ui")] public bool? AgUi { get; init; }
    [JsonPropertyName("level")] public string? Level { get; init; }
    [JsonPropertyName("audit_log")] public bool? AuditLog { get; init; }
    [JsonPropertyName("host_file_tools")] public bool? HostFileTools { get; init; }
    [JsonPropertyName("member_file_tools")] public bool? MemberFileTools { get; init; }
    [JsonPropertyName("blocked_commands")] public IReadOnlyList<string>? BlockedCommands { get; init; }
    [JsonPropertyName("command_rules")] public IReadOnlyList<CommandRule>? CommandRules { get; init; }
    [JsonPropertyName("disabled_command_rules")] public IReadOnlyList<string>? DisabledCommandRules { get; init; }
    [JsonPropertyName("always_allowed_commands")] public IReadOnlyList<string>? AlwaysAllowedCommands { get; init; }
    [JsonPropertyName("allowed_locations")] public IReadOnlyList<string>? AllowedLocations { get; init; }
    [JsonPropertyName("blocked_locations")] public IReadOnlyList<string>? BlockedLocations { get; init; }
    [JsonPropertyName("folder_limit_off")] public bool? FolderLimitOff { get; init; }
    [JsonPropertyName("allowed_system_folders")] public IReadOnlyList<string>? AllowedSystemFolders { get; init; }
    [JsonPropertyName("code_folder_use")] public CodeFolderUse? CodeFolderUse { get; init; }
    [JsonPropertyName("protected_files")] public IReadOnlyList<string>? ProtectedFiles { get; init; }
    [JsonPropertyName("secret_patterns")] public IReadOnlyList<string>? SecretPatterns { get; init; }

    /// <summary>What turns <paramref name="before"/> into <paramref name="after"/>. Null when nothing differs.</summary>
    public static GovernanceChanges? Between(GovernanceSettings before, GovernanceSettings after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        static string? Text(string a, string b) => string.Equals(a, b, StringComparison.Ordinal) ? null : b;
        static bool? Flag(bool a, bool b) => a == b ? null : b;
        static IReadOnlyList<T>? List<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) => a.SequenceEqual(b) ? null : b;
        static string Json(CodeFolderUse? use) => System.Text.Json.JsonSerializer.Serialize(use);

        var changes = new GovernanceChanges
        {
            Engine = Text(before.Engine, after.Engine),
            IntegrationViews = Text(before.IntegrationViews, after.IntegrationViews),
            AgUi = Flag(before.AgUi, after.AgUi),
            Level = Text(before.Level, after.Level),
            AuditLog = Flag(before.AuditLog, after.AuditLog),
            HostFileTools = Flag(before.HostFileTools, after.HostFileTools),
            MemberFileTools = Flag(before.MemberFileTools, after.MemberFileTools),
            BlockedCommands = List(before.BlockedCommands, after.BlockedCommands),
            CommandRules = List(before.CommandRules, after.CommandRules),
            DisabledCommandRules = List(before.DisabledCommandRules, after.DisabledCommandRules),
            AlwaysAllowedCommands = List(before.AlwaysAllowedCommands, after.AlwaysAllowedCommands),
            AllowedLocations = List(before.AllowedLocations, after.AllowedLocations),
            BlockedLocations = List(before.BlockedLocations, after.BlockedLocations),
            FolderLimitOff = Flag(before.FolderLimitOff, after.FolderLimitOff),
            AllowedSystemFolders = List(before.AllowedSystemFolders, after.AllowedSystemFolders),
            CodeFolderUse = after.CodeFolderUse is null || Json(before.CodeFolderUse) == Json(after.CodeFolderUse) ? null : after.CodeFolderUse,
            ProtectedFiles = List(before.ProtectedFiles, after.ProtectedFiles),
            SecretPatterns = List(before.SecretPatterns, after.SecretPatterns),
        };
        return changes == new GovernanceChanges() ? null : changes;
    }
}

/// <summary>The Governance page's settings, in this app or on the server it is connected to.</summary>
/// <remarks>Callers check that the person is an admin.</remarks>
public interface IGovernanceAdmin
{
    Task<GovernanceSettings> GetAsync(CancellationToken ct = default);

    /// <summary>Saves the changes. Returns why not, or null when saved.</summary>
    Task<string?> SaveAsync(GovernanceChanges changes, CancellationToken ct = default);

    /// <summary>What the command rules would do with a command. Nothing is run.</summary>
    Task<CommandTestResult> TestCommandAsync(string command, CancellationToken ct = default);

    /// <summary>What the folder rules say about a path on the computer the tools run on.</summary>
    Task<FolderCheck> TestPathAsync(string path, CancellationToken ct = default);
}
