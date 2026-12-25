namespace Sovrant.Runtime.Providers;

/// <summary>
/// The models offered for a provider that does not list its own, and the choices for "Try with another model".
/// </summary>
public static class KnownModels
{
    /// <summary>Models by provider kind.</summary>
    public static IReadOnlyDictionary<string, string[]> ByProvider { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["OpenAI"] = ["gpt-5", "gpt-4.1", "gpt-4.1-mini", "gpt-4.1-nano", "gpt-4o", "gpt-4o-mini", "o4-mini", "o3", "o3-mini", "o1", "o1-mini"],
        ["DeepSeek"] = ["deepseek-chat", "deepseek-reasoner"],
        ["Groq"] = ["llama-3.3-70b-versatile", "llama-3.1-8b-instant", "mixtral-8x7b-32768", "gemma2-9b-it"],
        ["Mistral"] = ["mistral-large-latest", "mistral-medium-latest", "mistral-small-latest", "open-mixtral-8x22b"],
        ["Together AI"] = ["meta-llama/Llama-3.3-70B-Instruct-Turbo", "meta-llama/Meta-Llama-3.1-8B-Instruct-Turbo", "mistralai/Mixtral-8x7B-Instruct-v0.1", "Qwen/Qwen2.5-72B-Instruct-Turbo"],
        ["Google"] = ["gemini-2.5-pro", "gemini-2.5-flash", "gemini-2.0-flash", "gemini-2.0-flash-lite"],
        ["Azure OpenAI"] = ["gpt-4o", "gpt-4o-mini", "gpt-4.1"],
    };

    /// <summary>The longest list a menu shows.</summary>
    private const int ChoiceLimit = 12;

    /// <summary>
    /// The other models a reply can be tried with: those already used in this conversation, then each allowed provider's
    /// own default and its known models. Never the model that made the reply.
    /// </summary>
    /// <param name="allowed">The profiles this person may use here.</param>
    /// <param name="used">Models that made earlier replies in this conversation.</param>
    /// <param name="current">The model to leave out.</param>
    public static IReadOnlyList<ModelPick> Choices(IReadOnlyList<ProviderProfile> allowed, IEnumerable<string?> used, string? current)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        ArgumentNullException.ThrowIfNull(used);

        var offered = allowed
            .SelectMany(p => new[] { p.DefaultModel }
                .Concat(ByProvider.GetValueOrDefault(p.ProviderKind) ?? [])
                .Where(m => !string.IsNullOrWhiteSpace(m))
                .Select(m => new ModelPick(p.ProfileId, m!)))
            .DistinctBy(p => p.Model, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var first = used
            .Select(m => offered.FirstOrDefault(o => string.Equals(o.Model, m, StringComparison.OrdinalIgnoreCase)))
            .OfType<ModelPick>();
        var defaults = allowed.Select(p => offered.FirstOrDefault(o => o.ProfileId == p.ProfileId && o.Model == p.DefaultModel)).OfType<ModelPick>();
        return first.Concat(defaults).Concat(offered)
            .Where(p => !string.Equals(p.Model, current, StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .Take(ChoiceLimit)
            .ToList();
    }
}
