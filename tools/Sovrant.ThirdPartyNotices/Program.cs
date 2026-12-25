using Sovrant.ThirdPartyNotices;

// dotnet run --project tools/Sovrant.ThirdPartyNotices            rewrites THIRD-PARTY-NOTICES.md
// dotnet run --project tools/Sovrant.ThirdPartyNotices -- --check fails if it is out of date
// Run "dotnet restore Sovrant.slnx" first: the package list comes from each app's project.assets.json.
var root = new DirectoryInfo(Directory.GetCurrentDirectory());
while (root is not null && !File.Exists(Path.Combine(root.FullName, "Sovrant.slnx")))
{
    root = root.Parent;
}

if (root is null)
{
    Console.Error.WriteLine("Run this from inside the Sovrant repository.");
    return 1;
}

var output = Path.Combine(root.FullName, "THIRD-PARTY-NOTICES.md");
string notices;
try
{
    notices = NoticesBuilder.Build(root.FullName);
}
catch (InvalidDataException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

if (!args.Contains("--check"))
{
    File.WriteAllText(output, notices);
    Console.WriteLine($"Wrote {output}");
    return 0;
}

if (File.Exists(output) && File.ReadAllText(output).ReplaceLineEndings("\n") == notices)
{
    Console.WriteLine("THIRD-PARTY-NOTICES.md is up to date.");
    return 0;
}

Console.Error.WriteLine(
    "THIRD-PARTY-NOTICES.md is out of date. Run: dotnet run --project tools/Sovrant.ThirdPartyNotices");
return 1;
