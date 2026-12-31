using System.Text.RegularExpressions;

namespace Sovrant.Server;

/// <summary>
/// Shared input validation helpers for HTTP-facing routes. Validates user-supplied
/// strings (session IDs, model names, etc.) before they reach domain logic that may
/// use them in file paths or external API calls.
/// </summary>
internal static partial class InputValidation
{
    // Session IDs: 1-128 chars, alphanumeric + hyphens + underscores + colons + dots.
    // @ is excluded — it is invalid in Windows filenames and can appear in email-derived IDs.
    [GeneratedRegex(@"^[a-zA-Z0-9._:\-]{1,128}$")]
    private static partial Regex SessionIdPattern();

    // Model names: 1-128 chars, alphanumeric + hyphens + underscores + dots + slashes + colons.
    [GeneratedRegex(@"^[a-zA-Z0-9._/:\-]{1,128}$")]
    private static partial Regex ModelNamePattern();

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="sessionId"/> is safe to use as
    /// a filesystem key and pool key. Rejects path traversal characters, whitespace,
    /// and excessively long values.
    /// </summary>
    public static bool IsValidSessionId(string? sessionId) =>
        sessionId is not null && SessionIdPattern().IsMatch(sessionId);

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="model"/> is a safe model identifier.
    /// </summary>
    public static bool IsValidModelName(string? model) =>
        model is not null && ModelNamePattern().IsMatch(model);

    // Resource IDs (workspace, project, user): 1-256 chars, same charset as session IDs.
    // @ excluded for the same reason as SessionIdPattern.
    [GeneratedRegex(@"^[a-zA-Z0-9._:\-]{1,256}$")]
    private static partial Regex ResourceIdPattern();

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="id"/> is a safe resource identifier
    /// (workspace ID, project ID, user ID). Rejects path traversal, whitespace, and oversized values.
    /// </summary>
    public static bool IsValidResourceId(string? id) =>
        id is not null && ResourceIdPattern().IsMatch(id);

    // User IDs are email addresses since V043, so unlike other resource IDs they may contain '@' (and '+').
    [GeneratedRegex(@"^[a-zA-Z0-9._:@+\-]{1,256}$")]
    private static partial Regex UserIdPattern();

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="userId"/> is a safe user identifier: an email-style id of letters,
    /// digits and <c>. _ : @ + -</c>, at most 256 characters. Rejects path traversal, whitespace, and oversized values.
    /// </summary>
    public static bool IsValidUserId(string? userId) =>
        userId is not null && UserIdPattern().IsMatch(userId);

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="slug"/> is safe for use as a workspace
    /// or project slug: letters, digits, hyphens, and underscores only, max 80 chars.
    /// </summary>
    public static bool IsValidSlug(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug) || slug.Length > 80) return false;
        foreach (var c in slug)
            if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_')) return false;
        return true;
    }
}
