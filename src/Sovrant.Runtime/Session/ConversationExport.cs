using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Session;

/// <summary>The file types a conversation can be saved as.</summary>
public enum ExportFormat
{
    /// <summary>To read or paste elsewhere.</summary>
    Markdown,

    /// <summary>Every message, for other tools.</summary>
    Json,
}

/// <summary>
/// Phase 152 — a conversation as a file, the same from Web and Desktop. The file leaves Sovrant's protection, so passwords
/// and keys it recognises are removed, and <c>sanitize</c> (the Trust Boundary) is applied to every text.
/// </summary>
public static class ConversationExport
{
    private const int ResultLimit = 2000;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A file name made from the conversation's title.</summary>
    public static string FileName(string? title, ExportFormat format)
    {
        var name = new string((title ?? string.Empty).Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : ' ').ToArray());
        name = string.Join('-', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > 60) name = name[..60].TrimEnd('-');
        return (name.Length == 0 ? "conversation" : name) + (format == ExportFormat.Json ? ".json" : ".md");
    }

    /// <summary>Writes the entries of the version on screen.</summary>
    /// <param name="title">The conversation's title.</param>
    /// <param name="entries">The entries <see cref="ISessionStore.LoadAsync"/> returns: the version on screen.</param>
    /// <param name="format">Markdown or JSON.</param>
    /// <param name="includeWork">Whether to include the results of commands and file changes.</param>
    /// <param name="sanitize">The Trust Boundary's one-way sanitizer, when there is one.</param>
    public static string Write(string? title, IReadOnlyList<SessionEntry> entries, ExportFormat format, bool includeWork, Func<string, string>? sanitize = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var secrets = new SecretDetector();
        string Clean(string text) => secrets.Redact(sanitize is null ? text : sanitize(text));

        var name = Clean(string.IsNullOrWhiteSpace(title) ? "Conversation" : title.Trim());
        var kept = entries
            .Where(e => e.Role is "user" or "assistant" ? e.Content.Length > 0 : includeWork && e.Role == "tool_result")
            .Select(e =>
            {
                var text = Clean(e.Content);
                if (e.Role == "tool_result" && text.Length > ResultLimit) text = text[..ResultLimit] + "\n… (cut short)";
                return (Entry: e, Text: text);
            })
            .ToList();

        if (format == ExportFormat.Json)
        {
            return JsonSerializer.Serialize(new
            {
                title = name,
                messages = kept.Select(k => new
                {
                    role = k.Entry.Role,
                    content = k.Text,
                    timestamp = k.Entry.Timestamp,
                    model = k.Entry.Model,
                    tool = k.Entry.ToolName,
                    failed = k.Entry.IsError ? true : (bool?)null,
                }),
            }, Json);
        }

        var file = new StringBuilder().Append("# ").AppendLine(name.ReplaceLineEndings(" "));
        foreach (var (entry, text) in kept)
        {
            var when = entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            file.AppendLine();
            if (entry.Role == "tool_result")
            {
                // A fence longer than any in the result, so the result cannot end it.
                var fence = "```";
                while (text.Contains(fence, StringComparison.Ordinal)) fence += '`';
                file.Append(CultureInfo.InvariantCulture, $"### {entry.ToolName ?? "Tool"}{(entry.IsError ? " (failed)" : "")}").AppendLine();
                file.AppendLine().AppendLine(fence).AppendLine(text).AppendLine(fence);
            }
            else
            {
                var who = entry.Role == "user" ? "You" : "Sovrant";
                var model = entry.Role == "assistant" && entry.Model is { } m ? $"{m} · " : string.Empty;
                file.Append(CultureInfo.InvariantCulture, $"## {who} ({model}{when})").AppendLine();
                file.AppendLine().AppendLine(text);
            }
        }

        return file.ToString();
    }
}
