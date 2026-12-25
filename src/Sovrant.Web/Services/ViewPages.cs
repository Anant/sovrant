using System.Collections.Concurrent;
using System.Security.Cryptography;
using Sovrant.Runtime.Mcp.Views;

namespace Sovrant.Web.Services;

/// <summary>
/// The views being shown, each under an address nobody can guess, for the page's closed frame to load. Held in memory
/// for a short while: the frame asks for its page once.
/// </summary>
public sealed class ViewPages
{
    private const int MaxHeld = 200;
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, (ViewDocument Document, DateTimeOffset Until)> _pages = new(StringComparer.Ordinal);

    public string Add(ViewDocument document)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (key, page) in _pages)
        {
            if (page.Until < now) _pages.TryRemove(key, out _);
        }
        while (_pages.Count >= MaxHeld)
        {
            _pages.TryRemove(_pages.MinBy(p => p.Value.Until).Key, out _);
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _pages[token] = (document, now + Kept);
        return "/view/" + token;
    }

    public ViewDocument? Find(string token) =>
        _pages.TryGetValue(token, out var page) && page.Until >= DateTimeOffset.UtcNow ? page.Document : null;
}
