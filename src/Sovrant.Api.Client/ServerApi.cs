using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Sovrant.Client.Remote;

/// <summary>Reads and changes things over the server's REST API. The server decides what the signed-in person may do.</summary>
internal sealed class ServerApi(IHttpClientFactory httpClientFactory)
{
    private readonly HttpClient _http = httpClientFactory.CreateClient("SovrantApi");

    /// <summary>Joins path segments, escaping each value.</summary>
    internal static string Path(FormattableString path) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, path.Format, [.. path.GetArguments().Select(a => (object)Uri.EscapeDataString(a?.ToString() ?? string.Empty))]);

    /// <summary>Reads a value, or the named property of the answer. Default when it does not exist or is not this person's to see.</summary>
    internal async Task<T?> GetAsync<T>(string path, string? property = null, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(new Uri(path, UriKind.Relative), ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            return default;
        response.EnsureSuccessStatusCode();
        if (property is null)
            return await response.Content.ReadFromJsonAsync<T>(ct);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return answer.TryGetProperty(property, out var value) ? value.Deserialize<T>(JsonSerializerOptions.Web) : default;
    }

    /// <summary>Changes something and returns the server's answer. The caller disposes it and decides what a refusal means.</summary>
    internal async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await _http.SendAsync(request, ct);
    }

    /// <summary>Changes something. False when the server refused it.</summary>
    internal async Task<bool> TryAsync(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        using var response = await SendAsync(method, path, body, ct);
        return !IsRefusal(response) && response.EnsureSuccessStatusCode() is not null;
    }

    /// <summary>Changes something and reads the result. Default when the server refused it.</summary>
    internal async Task<T?> TryAsync<T>(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        using var response = await SendAsync(method, path, body, ct);
        if (IsRefusal(response))
            return default;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct);
    }

    /// <summary>The server's reason for a refusal, and its code when it has one.</summary>
    internal static async Task<(string Message, string? Code)> ReadRefusalAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return (Read("error") ?? "The server refused this.", Read("code"));
            string? Read(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return ("The server refused this.", null);
        }
    }

    internal static bool IsRefusal(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict;

    /// <summary>For what only the server's own screens offer.</summary>
    internal static NotSupportedException OnServerOnly() => new("This is managed on the server, not from a connected app.");
}
