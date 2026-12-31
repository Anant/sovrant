using System.Text.RegularExpressions;

namespace Sovrant.Runtime.TrustBoundary;

/// <summary>Detects common PII patterns: emails, phone numbers, SSNs, credit cards, internal IPs.</summary>
public sealed partial class PiiDetector : IPatternDetector
{
    // ── Compiled regex patterns ────────────────────────────────────────

    [GeneratedRegex(@"[a-zA-Z0-9._%+\-]+@[a-zA-Z0-9.\-]+\.[a-zA-Z]{2,}", RegexOptions.Compiled)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<!\d)(\+?1[\s.\-]?)?\(?\d{3}\)?[\s.\-]?\d{3}[\s.\-]?\d{4}(?!\d)", RegexOptions.Compiled)]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"(?<!\d)\d{3}[\-\s]\d{2}[\-\s]\d{4}(?!\d)", RegexOptions.Compiled)]
    private static partial Regex SsnRegex();

    [GeneratedRegex(@"(?<!\d)[3-6]\d{3}[\-\s]?\d{4}[\-\s]?\d{4}[\-\s]?\d{4}(?!\d)", RegexOptions.Compiled)]
    private static partial Regex CreditCardRegex();

    // Internal/private IP ranges: 10.x.x.x, 172.16-31.x.x, 192.168.x.x
    [GeneratedRegex(@"(?<!\d)(?:10\.\d{1,3}\.\d{1,3}\.\d{1,3}|172\.(?:1[6-9]|2\d|3[01])\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3})(?!\d)", RegexOptions.Compiled)]
    private static partial Regex InternalIpRegex();

    // Ids Sovrant and others generate (32 hex digits, or the dashed GUID form, with at least one letter).
    [GeneratedRegex(@"(?<![0-9a-fA-F])(?=[0-9\-]*[a-fA-F])(?:[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})(?![0-9a-fA-F])", RegexOptions.Compiled)]
    private static partial Regex GeneratedIdRegex();

    private static readonly (Func<Regex> Pattern, string Category)[] s_patterns =
    [
        (EmailRegex, "EMAIL"),
        (PhoneRegex, "PHONE"),
        (SsnRegex, "SSN"),
        (CreditCardRegex, "CARD"),
        (InternalIpRegex, "IP"),
    ];

    public IReadOnlyList<Detection> Detect(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var results = new List<Detection>();
        // A run of digits inside an id is not a number of anyone's, and replacing it leaves an id that finds nothing.
        var ids = GeneratedIdRegex().Matches(text);

        foreach (var (patternFactory, category) in s_patterns)
        {
            foreach (Match match in patternFactory().Matches(text))
            {
                if (ids.Any(id => match.Index >= id.Index && match.Index + match.Length <= id.Index + id.Length)) continue;
                results.Add(new Detection(match.Index, match.Length, category, match.Value));
            }
        }

        // Sort by position so callers can process left-to-right.
        results.Sort((a, b) => a.Start.CompareTo(b.Start));
        return results;
    }
}
