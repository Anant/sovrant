using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

#pragma warning disable CA1054, CA1056 // the address is what the person typed, stored as text
namespace Sovrant.Runtime.Skills;

/// <summary>A skill found in a repository: the folder it is in, and either its package or why it was refused.</summary>
public sealed record FoundSkill(string Path, SkillPackage? Package, string? Refused);

/// <summary>What a repository holds at one commit.</summary>
public sealed record GitFind(string Url, string Path, string Commit, IReadOnlyList<FoundSkill> Skills);

public interface IGitSkillSource
{
    /// <summary>Reads the skills under an address. Nothing from the repository is run or checked out.</summary>
    Task<GitFind> FindAsync(string address, CancellationToken ct = default);
}

/// <summary>
/// Reads skills with <c>git</c> from a public HTTPS repository into a temporary bare copy: no checkout, so no hooks,
/// filters or links, and files are read one at a time against the limits.
/// </summary>
public sealed class GitSkillSource : IGitSkillSource
{
    private const int MaxSkills = 50;
    private const long MaxRepositoryBytes = 100 * 1024 * 1024;

    /// <summary>Splits "https://github.com/owner/repo/tree/main/skills/x" into the repository, branch and folder.</summary>
    internal static (Uri Repository, string? Branch, string Path) ParseAddress(string address)
    {
        var text = (address ?? string.Empty).Trim();
        if (text.Length > 0 && !text.Contains("://", StringComparison.Ordinal))
            text = "https://" + (text.Split('/')[0].Contains('.', StringComparison.Ordinal) ? text : "github.com/" + text);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || uri.Query.Length > 0)
            throw new SkillException("Give the https address of a public repository, with no password or key in it.");

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        var marker = parts.FindIndex(p => p is "tree" or "blob");
        var dash = marker > 0 && parts[marker - 1] == "-" ? marker - 1 : marker; // GitLab writes /-/tree/
        var repository = marker < 0 ? parts : parts.Take(dash).ToList();
        if (repository.Count < 2)
            throw new SkillException("That address doesn't name a repository.");
        var branch = marker >= 0 && parts.Count > marker + 1 ? parts[marker + 1] : null;
        var path = marker >= 0 ? string.Join('/', parts.Skip(marker + 2)) : string.Empty;
        if (path.EndsWith("SKILL.md", StringComparison.Ordinal))
            path = path[..^"SKILL.md".Length].TrimEnd('/');
        if (branch?.StartsWith('-', StringComparison.Ordinal) == true)
            throw new SkillException("That branch name can't be used.");
        return (new Uri($"https://{uri.Authority}/{string.Join('/', repository.Select(Uri.EscapeDataString))}"), branch, path);
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return false;
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return !address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal && !address.IsIPv6Multicast && (b[0] & 0xFE) != 0xFC;
        return b[0] is not (0 or 10 or 127) && b[0] < 224
            && !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && b[1] == 168) && !(b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    public async Task<GitFind> FindAsync(string address, CancellationToken ct = default)
    {
        var (repository, branch, path) = ParseAddress(address);
        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(repository.DnsSafeHost, ct).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            throw new SkillException($"{repository.Host} can't be found.", ex);
        }
        // A shared server must not be talked into reading from its own network.
        if (addresses.Length == 0 || !addresses.All(IsPublic))
            throw new SkillException("Only public repositories can be imported.");

        var folder = Directory.CreateTempSubdirectory("sovrant-skill-").FullName;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var pin = string.Create(CultureInfo.InvariantCulture, $"{repository.DnsSafeHost}:{repository.Port}:{string.Join(',', addresses.Select(a => a.ToString()))}");
            List<string> clone = ["-c", "http.followRedirects=false", "-c", $"http.curloptResolve={pin}", "-c", "protocol.allow=never", "-c", "protocol.https.allow=always",
                "clone", "--bare", "--depth", "1", "--single-branch", "--no-tags"];
            if (branch is not null)
                clone.AddRange(["--branch", branch]);
            // With redirects off, ask for the address Git hosts serve directly.
            clone.AddRange(["--", repository.AbsoluteUri.EndsWith(".git", StringComparison.Ordinal) ? repository.AbsoluteUri : repository.AbsoluteUri + ".git", folder]);
            await RunAsync(null, clone, folder, timeout.Token).ConfigureAwait(false);

            var commit = Encoding.UTF8.GetString(await RunAsync(folder, ["rev-parse", "HEAD"], null, timeout.Token).ConfigureAwait(false)).Trim();
            var tree = await ReadTreeAsync(folder, path, timeout.Token).ConfigureAwait(false);
            var roots = tree.Where(e => e.Path.Split('/')[^1] == "SKILL.md")
                .Select(e => e.Path[..^"SKILL.md".Length])
                .OrderBy(r => r, StringComparer.Ordinal)
                .ToList();
            if (roots.Count == 0)
                throw new SkillException("There is no SKILL.md there.");

            var found = new List<FoundSkill>();
            foreach (var root in roots.Take(MaxSkills))
            {
                var name = root.TrimEnd('/');
                var mine = tree.Where(e => e.Path.StartsWith(root, StringComparison.Ordinal)
                    && !roots.Any(o => o.Length > root.Length && o.StartsWith(root, StringComparison.Ordinal) && e.Path.StartsWith(o, StringComparison.Ordinal))).ToList();
                try
                {
                    if (mine.Any(e => e.Mode == "120000"))
                        throw new SkillException("It holds a link. Skills can't hold links.");
                    if (mine.Count > SkillFileChecks.MaxFiles)
                        throw new SkillException($"A skill can hold up to {SkillFileChecks.MaxFiles} files.");
                    if (mine.Sum(e => e.Size) > SkillFileChecks.MaxTotalBytes)
                        throw new SkillException("It is too large.");
                    var files = new List<(string, byte[])>();
                    foreach (var entry in mine)
                        files.Add((entry.Path[root.Length..], await RunAsync(folder, ["cat-file", "blob", entry.Hash], null, timeout.Token).ConfigureAwait(false)));
                    found.Add(new FoundSkill(name, SkillFileChecks.Check(files), null));
                }
                catch (SkillException ex)
                {
                    found.Add(new FoundSkill(name, null, ex.Message));
                }
            }
            return new GitFind(repository.AbsoluteUri, path, commit, found);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new SkillException("The repository took too long to read.", ex);
        }
        finally
        {
            Delete(folder);
        }
    }

    private sealed record TreeEntry(string Mode, string Hash, long Size, string Path);

    private static async Task<List<TreeEntry>> ReadTreeAsync(string folder, string path, CancellationToken ct)
    {
        var listing = Encoding.UTF8.GetString(await RunAsync(folder, ["ls-tree", "-r", "-l", "-z", "--full-tree", "HEAD"], null, ct).ConfigureAwait(false));
        var prefix = path.Length == 0 ? string.Empty : path + "/";
        var entries = new List<TreeEntry>();
        foreach (var line in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // "<mode> <type> <hash> <size>\t<path>"
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            var meta = line[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var name = line[(tab + 1)..];
            if (meta[1] == "blob" && name.StartsWith(prefix, StringComparison.Ordinal))
                entries.Add(new TreeEntry(meta[0], meta[2], long.Parse(meta[3], CultureInfo.InvariantCulture), name));
        }
        return entries;
    }

    private static async Task<byte[]> RunAsync(string? folder, IReadOnlyList<string> arguments, string? watch, CancellationToken ct)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (folder is not null)
        {
            start.ArgumentList.Add("--git-dir");
            start.ArgumentList.Add(folder);
        }
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // No prompts, and none of the person's own Git settings, keys or saved passwords.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_ASKPASS"] = string.Empty;

        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new SkillException("Git isn't installed here, so repositories can't be imported.", ex);
        }

        using (process)
        {
            try
            {
                using var output = new MemoryStream();
#pragma warning disable CA2025 // both reads are awaited below, and the process is killed before it is disposed
                var copy = process.StandardOutput.BaseStream.CopyToAsync(output, ct);
                var error = process.StandardError.ReadToEndAsync(ct);
                while (!process.HasExited)
                {
                    if (watch is not null && Size(watch) > MaxRepositoryBytes)
                        throw new SkillException("The repository is too large to import from.");
                    await Task.WhenAny(process.WaitForExitAsync(ct), Task.Delay(250, ct)).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }
                await copy.ConfigureAwait(false);
                await error.ConfigureAwait(false);
                if (process.ExitCode != 0)
                    throw new SkillException("The repository couldn't be read. Check the address, and that it is public.");
                return output.ToArray();
#pragma warning restore CA2025
            }
            finally
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
        }
    }

    private static long Size(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch (IOException)
        {
            return 0; // git renames files while we look
        }
    }

    private static void Delete(string folder)
    {
        try
        {
            // Git marks its pack files read-only, which Windows won't delete.
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
                file.IsReadOnly = false;
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary folder left behind is cleared by the system.
        }
    }
}
