namespace Sovrant.Cli;

/// <summary>Checks an address before <c>sovrant connect</c> switches to it.</summary>
internal static class ServerAddress
{
    /// <summary>Why <paramref name="url"/> can't be connected to, or null when a server answers there.</summary>
    internal static async Task<string?> CheckAsync(string url, HttpClient http, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttp && address.Scheme != Uri.UriSchemeHttps))
        {
            return $"'{url}' isn't a server address. Use one like https://my-server:5443 or http://localhost:5200.";
        }

        try
        {
            using var response = await http.GetAsync(new Uri(address, "/health"), ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? null
                : $"{url} answered, but not as a Sovrant server ({(int)response.StatusCode} from /health).";
        }
        catch (HttpRequestException ex)
        {
            return $"Couldn't reach a server at {url}: {ex.Message}";
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return $"Couldn't reach a server at {url}: it didn't answer in time.";
        }
    }
}
