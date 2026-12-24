namespace Sovrant.Runtime.Permissions;

/// <summary>The permission modes Settings offers, in words, the same on Web and Desktop.</summary>
public static class PermissionModeText
{
    private static readonly PermissionMode[] ForAdmins = [PermissionMode.Default, PermissionMode.AcceptEdits, PermissionMode.BypassPermissions];
    private static readonly PermissionMode[] ForMembers = [PermissionMode.Default, PermissionMode.AcceptEdits];

    /// <summary>What a person may choose. Only someone in charge of the install can turn the questions off.</summary>
    public static IReadOnlyList<PermissionMode> Choices(bool mayTurnQuestionsOff) => mayTurnQuestionsOff ? ForAdmins : ForMembers;

    public static string Describe(PermissionMode mode) => mode switch
    {
        PermissionMode.Default => "Ask each time",
        PermissionMode.AcceptEdits => "Edit files without asking",
        PermissionMode.BypassPermissions or PermissionMode.DontAsk => "Never ask",
        PermissionMode.Plan => "Plan only",
        _ => mode.ToString(),
    };
}
