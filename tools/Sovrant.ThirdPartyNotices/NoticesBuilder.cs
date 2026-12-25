using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Sovrant.ThirdPartyNotices;

internal static class NoticesBuilder
{
    private static readonly (string Project, string Label)[] Apps =
    [
        ("Sovrant.Cli", "CLI"), ("Sovrant.Desktop", "Desktop"), ("Sovrant.Server", "Server"), ("Sovrant.Web", "Web"),
    ];

    private static readonly string[] AssetGroups = ["runtime", "runtimeTargets", "native", "resource", "contentFiles"];

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string Build(string root)
    {
        var tool = Path.Combine(root, "tools", "Sovrant.ThirdPartyNotices");
        var manifest = JsonSerializer.Deserialize<Manifest>(
            File.ReadAllText(Path.Combine(tool, "components.json")), JsonOptions)
            ?? throw new InvalidDataException("components.json is empty.");

        var packages = ReadShippedPackages(root);
        var errors = new List<string>();
        var rows = new List<Component>();

        // Licence and notice files shipped inside packages, stored once per distinct text.
        var packagedTexts = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var package in packages.Values)
        {
            var metadata = XDocument.Load(Path.Combine(package.Directory, $"{package.Id.ToLowerInvariant()}.nuspec"))
                .Root!.Elements().First(e => e.Name.LocalName == "metadata");
            string Value(string name) =>
                metadata.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";

            manifest.Overrides.TryGetValue(package.Id, out var fix);
            var declared = metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "license");
            var license = fix?.License
                ?? (declared?.Attribute("type")?.Value == "expression" ? declared.Value.Trim() : null);

            // A licence outside the allowed list needs a person to read it, unless components.json records it.
            if (license is null || (fix?.License is null && !manifest.AllowedLicenses.Contains(license)))
            {
                errors.Add($"{package.Id} {package.Version}: licence '{license ?? "not declared"}' needs review.");
                continue;
            }

            var copyright = fix?.Copyright
                ?? (Value("copyright") is { Length: > 0 } c ? c : Value("authors"));
            if (!copyright.Contains("copyright", StringComparison.OrdinalIgnoreCase)
                && !copyright.Contains('©')
                && !copyright.Contains("(c)", StringComparison.OrdinalIgnoreCase))
            {
                copyright = $"Copyright (c) {copyright}";
            }

            var source = Value("projectUrl") is { Length: > 0 } url
                ? url
                : $"https://www.nuget.org/packages/{package.Id}/{package.Version}";

            rows.Add(new Component(
                $"{package.Id} {package.Version}", license, copyright, string.Join(", ", package.UsedIn), source));

            foreach (var file in package.NoticeFiles)
            {
                var text = Normalize(File.ReadAllText(Path.Combine(package.Directory, file)));
                if (!packagedTexts.TryGetValue(text, out var owners))
                {
                    packagedTexts[text] = owners = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                }

                owners.Add($"{package.Id} {package.Version} ({Path.GetFileName(file)})");
            }
        }

        var present = packages.Values.Select(p => $"{p.Id}/{p.Version}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var component in manifest.Bundled)
        {
            // Code bundled inside a package is recorded by hand, so a version change must be re-read.
            foreach (var carrier in component.Inside?.Split(", ") ?? [])
            {
                if (!present.Contains(carrier))
                {
                    errors.Add($"{component.Name}: {carrier} is no longer shipped. Update components.json.");
                }
            }

            rows.Add(new Component(
                component.Name, component.License, component.Copyright, component.UsedIn, component.Source));
        }

        if (errors.Count > 0)
        {
            throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        }

        return Write(tool, manifest, rows, packagedTexts);
    }

    private static SortedDictionary<string, Package> ReadShippedPackages(string root)
    {
        var packages = new SortedDictionary<string, Package>(StringComparer.OrdinalIgnoreCase);

        foreach (var (project, label) in Apps)
        {
            var assetsPath = Path.Combine(root, "src", project, "obj", "project.assets.json");
            if (!File.Exists(assetsPath))
            {
                throw new InvalidDataException($"{assetsPath} is missing. Run: dotnet restore Sovrant.slnx");
            }

            using var assets = JsonDocument.Parse(File.ReadAllText(assetsPath));
            var folder = assets.RootElement.GetProperty("packageFolders").EnumerateObject().First().Name;
            var libraries = assets.RootElement.GetProperty("libraries");

            foreach (var target in assets.RootElement.GetProperty("targets").EnumerateObject())
            {
                foreach (var entry in target.Value.EnumerateObject())
                {
                    if (entry.Value.GetProperty("type").GetString() != "package")
                    {
                        continue;
                    }

                    var library = libraries.GetProperty(entry.Name);
                    var files = library.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToList();

                    // Build-only and analyzer packages put nothing into the output, so they are left out.
                    var ships = AssetGroups.Any(group =>
                            entry.Value.TryGetProperty(group, out var items)
                            && items.EnumerateObject().Any(i => !i.Name.EndsWith("_._", StringComparison.Ordinal)))
                        || files.Any(f => f.StartsWith("staticwebassets/", StringComparison.Ordinal));
                    if (!ships)
                    {
                        continue;
                    }

                    if (!packages.TryGetValue(entry.Name, out var package))
                    {
                        var parts = entry.Name.Split('/');
                        packages[entry.Name] = package = new Package(
                            parts[0],
                            parts[1],
                            Path.Combine(folder, library.GetProperty("path").GetString()!),
                            files.Where(IsNoticeFile).Order(StringComparer.Ordinal).ToList(),
                            new SortedSet<string>(StringComparer.Ordinal));
                    }

                    package.UsedIn.Add(label);
                }
            }
        }

        return packages;
    }

    private static bool IsNoticeFile(string path)
    {
        var name = Path.GetFileName(path);
        return !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            && (name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("NOTICE", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("THIRD", StringComparison.OrdinalIgnoreCase));
    }

    private static string Write(
        string tool,
        Manifest manifest,
        List<Component> rows,
        SortedDictionary<string, SortedSet<string>> packagedTexts)
    {
        var md = new StringBuilder();
        md.Append("# Third-party notices\n\n")
          .Append("Sovrant includes the third-party software, fonts and icons listed below. ")
          .Append("Each remains under its own licence, which Sovrant's own [LICENSE](LICENSE) does not replace.\n\n")
          .Append("<!-- Generated by tools/Sovrant.ThirdPartyNotices. Do not edit by hand. -->\n\n")
          .Append("## Components\n\n")
          .Append("| Component | Licence | Copyright | Used in | Source |\n")
          .Append("|---|---|---|---|---|\n");

        static string Cell(string value) => value.ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);
        foreach (var row in rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            md.Append($"| {Cell(row.Name)} | {Cell(row.License)} | {Cell(row.Copyright)} | {Cell(row.UsedIn)} | <{row.Source}> |\n");
        }

        void Section(string title, string text)
        {
            // Four tildes, so that fences inside a licence text cannot close the block.
            md.Append($"\n### {title}\n\n~~~~text\n{text}\n~~~~\n");
        }

        md.Append("\n## Licence texts\n\n")
          .Append("Each text applies to the components marked with that licence above, with their copyright lines.\n");
        foreach (var license in manifest.AllowedLicenses.Order(StringComparer.Ordinal))
        {
            Section(license, Normalize(File.ReadAllText(Path.Combine(tool, "licenses", $"{license}.txt"))));
        }

        md.Append("\n## Notices for bundled components\n");
        foreach (var component in manifest.Bundled.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var file in component.Files ?? [])
            {
                Section($"{component.Name}: {file}", Normalize(File.ReadAllText(Path.Combine(tool, "licenses", file))));
            }
        }

        md.Append("\n## Notices shipped inside packages\n");
        foreach (var (text, owners) in packagedTexts.OrderBy(p => p.Value.Min, StringComparer.OrdinalIgnoreCase))
        {
            Section(owners.Min!, $"Applies to: {string.Join(", ", owners)}\n\n{text}");
        }

        return md.ToString();
    }

    private static string Normalize(string text) =>
        string.Join('\n', text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd())).Trim('\n');

    private sealed record Package(
        string Id, string Version, string Directory, List<string> NoticeFiles, SortedSet<string> UsedIn);

    private sealed record Component(string Name, string License, string Copyright, string UsedIn, string Source);

    private sealed record Manifest(
        List<string> AllowedLicenses, Dictionary<string, Fix> Overrides, List<Bundled> Bundled);

    private sealed record Fix(string? License, string? Copyright);

    private sealed record Bundled(
        string Name, string License, string Copyright, string UsedIn, string Source, string? Inside, List<string>? Files);
}
