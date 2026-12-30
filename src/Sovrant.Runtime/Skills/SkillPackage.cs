using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

#pragma warning disable CA1002 // a plain list of files to check
namespace Sovrant.Runtime.Skills;

/// <summary>A skill that has passed the file checks and can be saved.</summary>
public sealed record SkillPackage(SkillMarkdown Markdown, IReadOnlyList<SkillFile> Files, IReadOnlyList<string> Warnings)
{
    public IEnumerable<SkillFile> Scripts => Files.Where(f => f.IsScript);
}

/// <summary>
/// Phase 169 - the checks on every upload and Git import. One failure refuses the whole skill.
/// They lower the risk; they are not a virus scanner.
/// </summary>
public static partial class SkillFileChecks
{
    public const int MaxZipBytes = 5 * 1024 * 1024;
    public const int MaxTotalBytes = 20 * 1024 * 1024;
    public const int MaxFiles = 100;

    private static readonly HashSet<string> s_scriptExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".py", ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".bat", ".cmd", ".js", ".mjs", ".cjs", ".ts", ".rb", ".pl", ".php", ".lua", ".r", ".csx",
    };

    // Office files with macros are zips, so their content is refused as an archive whatever they are called.
    private static readonly (byte[] Magic, string What)[] s_refused =
    [
        ([(byte)'M', (byte)'Z'], "a program"),
        ([0x7F, (byte)'E', (byte)'L', (byte)'F'], "a program"),
        ([0xCF, 0xFA, 0xED, 0xFE], "a program"),
        ([0xCE, 0xFA, 0xED, 0xFE], "a program"),
        ([0xFE, 0xED, 0xFA, 0xCF], "a program"),
        ([0xFE, 0xED, 0xFA, 0xCE], "a program"),
        ([0xCA, 0xFE, 0xBA, 0xBE], "a program"),
        ([(byte)'P', (byte)'K', 3, 4], "an archive or Office file"),
        ([0x1F, 0x8B], "an archive"),
        ([(byte)'7', (byte)'z', 0xBC, 0xAF], "an archive"),
        ([(byte)'R', (byte)'a', (byte)'r', (byte)'!'], "an archive"),
        ([(byte)'B', (byte)'Z', (byte)'h'], "an archive"),
        ([0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z'], "an archive"),
        ([0xD0, 0xCF, 0x11, 0xE0], "an installer or old Office file"),
    ];

    private static readonly byte[][] s_pictures =
    [
        [0x89, (byte)'P', (byte)'N', (byte)'G'],
        [0xFF, 0xD8, 0xFF],
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8'],
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F'],
        [(byte)'%', (byte)'P', (byte)'D', (byte)'F'],
    ];

    [GeneratedRegex(@"(curl|wget|iwr|Invoke-WebRequest|DownloadString|DownloadFile)\b[^\n]*(\||;|&&)\s*(sh|bash|zsh|python3?|iex|powershell|pwsh)\b|\biex\s*\(|download[^\n.]{0,60}\b(and|then) (run|execute|install)", RegexOptions.IgnoreCase)]
    private static partial Regex DownloadAndRun();

    /// <summary>Unpacks a zip in memory, stopping at the limits.</summary>
    public static List<(string Path, byte[] Content)> Unzip(byte[] zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        if (zip.Length > MaxZipBytes)
            throw new SkillException($"A zip can be up to {MaxZipBytes / 1024 / 1024} MB.");
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
            var entries = new List<(string, byte[])>();
            long total = 0;
            var buffer = new byte[81920];
            foreach (var entry in archive.Entries)
            {
                // The Unix file type sits in the top bits; 0xA000 is a link.
                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new SkillException($"{entry.FullName} is a link. Skills can't hold links.");
                if (entry.FullName.EndsWith('/', StringComparison.Ordinal) || entry.FullName.EndsWith('\\', StringComparison.Ordinal))
                    continue;
                if (IsClutter(entry.FullName))
                    continue;
                if (entries.Count >= MaxFiles)
                    throw new SkillException($"A skill can hold up to {MaxFiles} files.");
                using var from = entry.Open();
                using var to = new MemoryStream();
                int read;
                // Counted while unpacking: the sizes a zip states can't be trusted.
                while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > MaxTotalBytes)
                        throw new SkillException($"A skill can be up to {MaxTotalBytes / 1024 / 1024} MB unpacked.");
                    to.Write(buffer, 0, read);
                }
                entries.Add((entry.FullName, to.ToArray()));
            }
            return entries;
        }
        catch (InvalidDataException ex)
        {
            throw new SkillException("That file isn't a zip Sovrant can read.", ex);
        }
    }

    private static bool IsClutter(string path) =>
        path.StartsWith("__MACOSX/", StringComparison.Ordinal) || path.EndsWith(".DS_Store", StringComparison.Ordinal) || path.EndsWith("Thumbs.db", StringComparison.Ordinal);

    /// <summary>Checks a skill's files and reads its SKILL.md. The files may sit in one folder, which is dropped.</summary>
    public static SkillPackage Check(IReadOnlyList<(string Path, byte[] Content)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        files = files.Where(f => !IsClutter(f.Path.Replace('\\', '/'))).ToList();
        if (files.Count == 0)
            throw new SkillException("There are no files to add.");
        if (files.Count > MaxFiles)
            throw new SkillException($"A skill can hold up to {MaxFiles} files.");
        if (files.Sum(f => (long)f.Content.Length) > MaxTotalBytes)
            throw new SkillException($"A skill can be up to {MaxTotalBytes / 1024 / 1024} MB.");

        var problems = new List<string>();
        var paths = new List<(string Path, byte[] Content)>();
        foreach (var (raw, content) in files)
        {
            var path = raw.Replace('\\', '/');
            var parts = path.Split('/');
            if (path.StartsWith('/', StringComparison.Ordinal) || path.Contains(':', StringComparison.Ordinal) || parts.Any(p => p is "" or "." or "..") || path.Any(char.IsControl))
                problems.Add($"{raw} points outside the skill's folder.");
            else
                paths.Add((path, content));
        }

        // A folder or zip usually wraps the skill in one folder.
        var manifest = paths.Select(p => p.Path).Where(p => p.Split('/')[^1] == "SKILL.md").OrderBy(p => p.Length).FirstOrDefault();
        if (manifest is null && problems.Count == 0)
            throw new SkillException("There is no SKILL.md, so this isn't a skill.");
        var root = manifest is null ? string.Empty : manifest[..^"SKILL.md".Length];

        var checkedFiles = new List<SkillFile>();
        foreach (var (path, content) in paths)
        {
            if (!path.StartsWith(root, StringComparison.Ordinal))
            {
                problems.Add($"{path} is outside the folder that holds SKILL.md.");
                continue;
            }
            var inside = path[root.Length..];
            var refused = s_refused.FirstOrDefault(r => content.AsSpan().StartsWith(r.Magic)).What;
            var picture = s_pictures.Any(m => content.AsSpan().StartsWith(m));
            var text = picture ? null : AsText(content);
            if (refused is not null && !(refused == "a program" && text is not null && text.StartsWith("MZ", StringComparison.Ordinal) && inside.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
                problems.Add($"{inside} is {refused}. Skills may hold text, scripts, pictures and PDFs only.");
            else if (!picture && text is null)
                problems.Add($"{inside} isn't text, a picture or a PDF.");
            else
                checkedFiles.Add(new SkillFile(inside, content, IsScript(inside, text)));
        }

        if (problems.Count > 0)
            throw new SkillException(string.Join("\n", problems.Take(5)));
        if (checkedFiles.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
            throw new SkillException("Two files in the skill have the same name.");

        var markdown = SkillMarkdown.Parse(AsText(checkedFiles.First(f => f.Path == "SKILL.md").Content)!);
        var warnings = new List<string>();
        if (checkedFiles.Any(f => f.IsScript))
            warnings.Add("Holds a script. It stays off until an admin allows it.");
        if (checkedFiles.Any(f => AsText(f.Content) is { } t && DownloadAndRun().IsMatch(t)))
            warnings.Add("It says to download and run a program from the internet. Add it only if you trust the authors.");
        return new SkillPackage(markdown, checkedFiles, warnings);
    }

    private static bool IsScript(string path, string? text) =>
        path.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase)
        || s_scriptExtensions.Contains(System.IO.Path.GetExtension(path))
        || text?.StartsWith("#!", StringComparison.Ordinal) == true;

    internal static string? AsText(byte[] content)
    {
        if (Array.IndexOf(content, (byte)0) >= 0)
            return null;
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
