using Microsoft.Extensions.Logging;

namespace Sovrant.Lsp;

/// <summary>
/// Manages the lifecycle of multiple <see cref="LspClient"/> instances,
/// one per configured language server. Maps file extensions to languages.
/// </summary>
public sealed class LspClientManager : ILspClientManager
{
    private readonly Dictionary<string, ILspClient> _clients;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _prepareLock = new(1, 1);
    private readonly Dictionary<string, string> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Language, string Path), string> _openDocuments = [];

    private static readonly TimeSpan s_startTimeout = TimeSpan.FromSeconds(60);
    private static readonly string[] s_projectFiles =
    [
        "*.sln", "*.slnx", "*.csproj", "package.json", "tsconfig.json", "pyproject.toml",
        "go.mod", "Cargo.toml", "pom.xml", "build.gradle", "build.gradle.kts",
    ];

    /// <summary>Extension-to-language mapping for common file types.</summary>
    private static readonly Dictionary<string, string> s_extensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "csharp",
        [".csx"] = "csharp",
        [".py"] = "python",
        [".pyi"] = "python",
        [".ts"] = "typescript",
        [".tsx"] = "typescript",
        [".js"] = "javascript",
        [".jsx"] = "javascript",
        [".go"] = "go",
        [".rs"] = "rust",
        [".java"] = "java",
        [".c"] = "c",
        [".cpp"] = "cpp",
        [".h"] = "c",
        [".hpp"] = "cpp",
        [".lua"] = "lua",
        [".rb"] = "ruby",
        [".swift"] = "swift",
        [".kt"] = "kotlin",
        [".zig"] = "zig",
    };

    public LspClientManager(IEnumerable<LspServerConfig> configs, ILoggerFactory loggerFactory, ILspClientFactory? clientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(configs);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _logger = loggerFactory.CreateLogger<LspClientManager>();
        _clients = new Dictionary<string, ILspClient>(StringComparer.OrdinalIgnoreCase);

        var factory = clientFactory ?? new DefaultLspClientFactory();
        foreach (var config in configs)
        {
            if (string.IsNullOrWhiteSpace(config.Language) || string.IsNullOrWhiteSpace(config.Command))
                continue;

            var logger = loggerFactory.CreateLogger($"Sovrant.Lsp.{config.Language}");
            _clients[config.Language] = factory.Create(config, logger);
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> Languages => [.. _clients.Keys];

    /// <inheritdoc/>
    public ILspClient? GetClient(string language) =>
        _clients.TryGetValue(language, out var client) ? client : null;

    /// <inheritdoc/>
    public ILspClient? GetClientForFile(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(ext)) return null;

        if (!s_extensionMap.TryGetValue(ext, out var language)) return null;
        return GetClient(language);
    }

    /// <inheritdoc/>
    public async Task<string?> PrepareAsync(ILspClient client, string filePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        var path = Path.GetFullPath(filePath);
        if (!File.Exists(path))
            return $"Error: file not found: {path}";

        await _prepareLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!client.IsRunning || !IsUnder(path, _roots.GetValueOrDefault(client.Language)))
            {
                var error = await StartForFileAsync(client, path, ct).ConfigureAwait(false);
                if (error is not null)
                    return error;
            }

            var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            var key = (client.Language, path);
            if (!_openDocuments.TryGetValue(key, out var sent))
                await client.NotifyDidOpenAsync(path, text, ct).ConfigureAwait(false);
            else if (!string.Equals(sent, text, StringComparison.Ordinal))
                await client.NotifyDidChangeAsync(path, text, ct).ConfigureAwait(false);
            _openDocuments[key] = text;
            return null;
        }
        catch (IOException ex)
        {
            return $"Error: language server for {client.Language}: {ex.Message}";
        }
        finally
        {
            _prepareLock.Release();
        }
    }

    // Starts (or restarts, for a file outside the current project) the server for a file's project.
    private async Task<string?> StartForFileAsync(ILspClient client, string path, CancellationToken ct)
    {
        foreach (var key in _openDocuments.Keys.Where(k => string.Equals(k.Language, client.Language, StringComparison.Ordinal)).ToList())
            _openDocuments.Remove(key);

        var root = FindProjectRoot(path);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(s_startTimeout);
        try
        {
            if (client.IsRunning)
                await client.StopAsync(ct).ConfigureAwait(false);
            await client.StartAsync(root, timeout.Token).ConfigureAwait(false);
            _roots[client.Language] = root;
            return null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Failed to start LSP server for {Language}", client.Language);
            await client.StopAsync(CancellationToken.None).ConfigureAwait(false);
            var reason = ex is OperationCanceledException ? "it did not answer." : ex.Message;
            return $"Error: language server for {client.Language} could not be started: {reason}";
        }
    }

    // The nearest repository folder, else the nearest folder with a project file, else the file's folder.
    private static string FindProjectRoot(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? withProjectFile = null;
        for (var dir = new DirectoryInfo(folder); dir?.Parent is not null; dir = dir.Parent)
        {
            if (string.Equals(dir.FullName, home, StringComparison.Ordinal))
                break;
            if (Path.Exists(Path.Combine(dir.FullName, ".git")))
                return dir.FullName;
            if (withProjectFile is null && HasProjectFile(dir))
                withProjectFile = dir.FullName;
        }

        return withProjectFile ?? folder;
    }

    private static bool HasProjectFile(DirectoryInfo dir)
    {
        try
        {
            return s_projectFiles.Any(pattern => dir.EnumerateFiles(pattern).Any());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string? root) =>
        root is not null && path.StartsWith(
            Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <inheritdoc/>
    public async Task StartAllAsync(string workspaceRoot, CancellationToken ct = default)
    {
        foreach (var (language, client) in _clients)
        {
            try
            {
                await client.StartAsync(workspaceRoot, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to start LSP server for {Language}", language);
            }
        }
    }

    /// <inheritdoc/>
    public async Task StopAllAsync(CancellationToken ct = default)
    {
        foreach (var (language, client) in _clients)
        {
            try
            {
                await client.StopAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to stop LSP server for {Language}", language);
            }
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await StopAllAsync(CancellationToken.None).ConfigureAwait(false);
        _prepareLock.Dispose();
    }
}
