using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Sovrant.Api.Config;

namespace Sovrant.Cli;

/// <summary>A provider setup offers, as the apps' setup screens do.</summary>
internal sealed record ProviderChoice(string Kind, string Label, string Address)
{
    public bool NeedsKey => !CredentialConfig.IsLocalProvider(Kind);
}

/// <summary>What asking a provider for its models came to.</summary>
internal enum ModelListOutcome { Listed, KeyRefused, Unavailable }

internal sealed record ModelList(ModelListOutcome Outcome, IReadOnlyList<string> Models);

/// <summary>The providers setup offers, and how it asks one whether a key works and which models it has.</summary>
internal static class ProviderCatalog
{
    internal static IReadOnlyList<ProviderChoice> Choices() =>
    [
        new("OpenRouter", "OpenRouter", "https://openrouter.ai/api/v1"),
        new("OpenAI", "OpenAI", "https://api.openai.com/v1"),
        new("Google", "Google", "https://generativelanguage.googleapis.com/v1beta/openai"),
        new("DeepSeek", "DeepSeek", "https://api.deepseek.com/v1"),
        new("Groq", "Groq", "https://api.groq.com/openai/v1"),
        new("Mistral", "Mistral", "https://api.mistral.ai/v1"),
        new("Together AI", "Together AI", "https://api.together.xyz/v1"),
        new("Azure OpenAI", "Azure OpenAI", ""),
        new("Ollama", "Ollama (on this computer, no key)", CredentialConfig.OllamaPrefillBaseUrl()),
        new("LM Studio", "LM Studio (on this computer, no key)", "http://localhost:1234/v1"),
        new("Custom", "Another OpenAI-compatible address", ""),
    ];

    internal static async Task<ModelList> ListModelsAsync(HttpClient http, string address, string key, CancellationToken ct)
    {
        var root = address.TrimEnd('/');
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));

            // OpenRouter lists its models to anyone, so its key is checked separately.
            if (new Uri(root).Host.Equals("openrouter.ai", StringComparison.OrdinalIgnoreCase))
            {
                using var check = await GetAsync(http, root + "/key", key, timeout.Token).ConfigureAwait(false);
                if (IsRefusal(check.StatusCode))
                    return new(ModelListOutcome.KeyRefused, []);
            }

            using var response = await GetAsync(http, root + "/models", key, timeout.Token).ConfigureAwait(false);
            if (IsRefusal(response.StatusCode))
                return new(ModelListOutcome.KeyRefused, []);
            if (!response.IsSuccessStatusCode)
                return new(ModelListOutcome.Unavailable, []);

            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return new(ModelListOutcome.Unavailable, []);

            var ids = data.EnumerateArray()
                .Select(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty("id", out var id) ? id.GetString() : null)
                .OfType<string>()
                .Where(id => id.Length > 0)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return ids.Count == 0 ? new(ModelListOutcome.Unavailable, []) : new(ModelListOutcome.Listed, ids);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or UriFormatException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return new(ModelListOutcome.Unavailable, []);
        }
    }

    private static bool IsRefusal(HttpStatusCode status) => status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;

    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, string url, string key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        if (key.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await http.SendAsync(request, ct).ConfigureAwait(false);
    }
}
