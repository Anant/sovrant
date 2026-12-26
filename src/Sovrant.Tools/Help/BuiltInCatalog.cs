using System.Globalization;
using System.Text;
using System.Text.Json;
using Sovrant.Runtime.Documents.Templates;
using Sovrant.Runtime.Knowledge;
using Sovrant.Runtime.Tools;

namespace Sovrant.Tools.Help;

/// <summary>One of the four tabs of "Built into Sovrant".</summary>
public enum BuiltInSection { Skills, Tools, CodeTemplates, DocumentTemplates }

/// <summary>
/// Something Sovrant ships. <see cref="Text"/> is Markdown shown by "Read"; <see cref="ChatSeed"/> is what "Use in chat" puts in the
/// message box (null where there is nothing to start, as for tools).
/// </summary>
public sealed record BuiltInItem(string Name, string? Command, string Description, string Text, string? ChatSeed);

/// <summary>
/// Phase 169 — what Sovrant ships, for the read-only Help page on Web and Desktop. It reads only the rows and code that came with
/// Sovrant, never anything a person or a team added.
/// </summary>
public sealed class BuiltInCatalog(IKnowledgeStore store, IToolRegistry tools, ITemplateRegistry templates)
{
    private const string BuiltInTier = "BuiltIn";

    /// <summary>The tab titles, in order.</summary>
    public static readonly IReadOnlyList<(BuiltInSection Section, string Title)> Sections =
    [
        (BuiltInSection.Skills, "Skills"),
        (BuiltInSection.Tools, "Tools"),
        (BuiltInSection.CodeTemplates, "Code templates"),
        (BuiltInSection.DocumentTemplates, "Document templates"),
    ];

    /// <summary>"32 skills", "1 tool".</summary>
    public static string CountText(BuiltInSection section, int count)
    {
        var noun = section switch
        {
            BuiltInSection.Skills => "skill",
            BuiltInSection.Tools => "tool",
            BuiltInSection.CodeTemplates => "code template",
            _ => "document template",
        };
        return string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : "s")}");
    }

    public async Task<IReadOnlyList<BuiltInItem>> ListAsync(BuiltInSection section, CancellationToken ct = default) => section switch
    {
        BuiltInSection.Skills => await SkillsAsync(ct).ConfigureAwait(false),
        BuiltInSection.Tools => Tools(),
        BuiltInSection.CodeTemplates => CodeTemplates(),
        _ => await DocumentTemplatesAsync(ct).ConfigureAwait(false),
    };

    private async Task<IReadOnlyList<BuiltInItem>> SkillsAsync(CancellationToken ct)
    {
        var rows = await store.GetAllAsync("skills", KnowledgeScope.Base, ct).ConfigureAwait(false);
        return rows.Where(r => r.Tier == BuiltInTier)
            .Select(r => new BuiltInItem(Title(r.Name), r.Trigger, r.Description, r.Body,
                string.IsNullOrWhiteSpace(r.Trigger) ? null : r.Trigger + " "))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // Tools from connected apps (mcp__…) are the team's, not Sovrant's.
    private List<BuiltInItem> Tools() => tools.GetDefinitions()
        .Where(t => !t.Name.StartsWith("mcp__", StringComparison.Ordinal))
        .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
        .Select(t => new BuiltInItem(t.Name, null, FirstSentence(t.Description), ToolText(t.Description, t.InputSchema), null))
        .ToList();

    private static List<BuiltInItem> CodeTemplates() => LanguageGuidelines.All
        .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => new BuiltInItem(g.Name, null, g.Description, g.Body.Trim(),
            $"Follow Sovrant's {g.Name} for this: "))
        .ToList();

    private async Task<IReadOnlyList<BuiltInItem>> DocumentTemplatesAsync(CancellationToken ct)
    {
        // Ids a person added to the store are left out; the templates written in code have no row at all.
        var shipped = await store.GetAllAsync("document-templates", KnowledgeScope.Base, ct).ConfigureAwait(false);
        var added = await store.GetAllAsync("document-templates", KnowledgeScope.Global, ct).ConfigureAwait(false);
        var builtInIds = shipped.Where(r => r.Tier == BuiltInTier).Select(r => r.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var addedOnly = added.Select(r => r.Slug).Where(s => !builtInIds.Contains(s)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return templates.All
            .Where(t => !addedOnly.Contains(t.Id))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => new BuiltInItem(t.Name, null, t.Description ?? string.Empty, TemplateText(t),
                $"I'd like to create a document from the {t.Name} template. Please help me fill in the required information."))
            .ToList();
    }

    private static string ToolText(string? description, JsonElement schema)
    {
        var sb = new StringBuilder(description?.Trim() ?? string.Empty);
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("properties", out var props)) return sb.ToString();

        var required = schema.TryGetProperty("required", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(r => r.GetString()).ToHashSet(StringComparer.Ordinal)
            : [];
        var any = false;
        foreach (var prop in props.EnumerateObject())
        {
            if (!any) sb.Append("\n\n**What it needs**\n");
            any = true;
            var about = prop.Value.TryGetProperty("description", out var d) ? d.GetString() : null;
            sb.Append("\n- `").Append(prop.Name).Append('`');
            if (required.Contains(prop.Name)) sb.Append(" (required)");
            if (!string.IsNullOrWhiteSpace(about)) sb.Append(": ").Append(about);
        }
        return sb.ToString();
    }

    private static string TemplateText(IDocumentTemplate template)
    {
        var sb = new StringBuilder(template.Description);
        if (template.Fields.Count == 0) return sb.ToString();
        sb.Append("\n\n**What it asks for**\n");
        foreach (var field in template.Fields)
        {
            sb.Append("\n- ").Append(Title(field.Name));
            if (field.Required) sb.Append(" (required)");
            if (!string.IsNullOrWhiteSpace(field.Description)) sb.Append(": ").Append(field.Description);
        }
        return sb.ToString();
    }

    // "architecture-decision" and "client_name" read as "Architecture decision" and "Client name".
    private static string Title(string slug)
    {
        var words = slug.Replace('-', ' ').Replace('_', ' ').Trim();
        return words.Length == 0 ? slug : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private static string FirstSentence(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        var end = value.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? value : value[..(end + 1)];
    }
}
