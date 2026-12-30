using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sovrant.Runtime.ChatFiles;

/// <summary>
/// Keeps attached files on this machine's disk, one folder per chat under <c>~/.sovrant/chat-files</c>
/// (or <c>SOVRANT_CHAT_FILES_ROOT</c>). A file sits in a folder of its own, its record beside that folder.
/// </summary>
public sealed class LocalChatFileStore : IChatFiles, IDisposable
{
    private readonly string _root;
    private readonly SemaphoreSlim _records = new(1, 1);

    public LocalChatFileStore(
        string? root = null, long? maxFileBytes = null, IEnumerable<Library.ILibraryTextExtractor>? extractors = null)
    {
        Extractors = [.. extractors ?? []];
        _root = Path.GetFullPath(root
            ?? Environment.GetEnvironmentVariable("SOVRANT_CHAT_FILES_ROOT")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sovrant", "chat-files"));
        MaxFileBytes = maxFileBytes ?? ChatFileLimits.FromEnvironment();
    }

    public long MaxFileBytes { get; }

    /// <summary>The readers for documents attached to a chat.</summary>
    internal IReadOnlyList<Library.ILibraryTextExtractor> Extractors { get; }

    public void Dispose() => _records.Dispose();

    public async Task<ChatFile> AddAsync(string sessionId, string name, Stream content, string? userId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(content);
        var safe = SafeName(name);
        var chat = ChatFolder(sessionId);
        var id = Guid.NewGuid().ToString("N");
        var folder = Path.Combine(chat, id);
        Directory.CreateDirectory(folder);
        var kept = false;
        try
        {
            long size = 0;
            var target = new FileStream(Path.Combine(folder, safe), FileMode.CreateNew, FileAccess.Write);
            await using (target.ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                int read;
                // Counted while copying: the length a client states is not to be trusted.
                while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    size += read;
                    if (size > MaxFileBytes)
                        throw new ChatFileException($"'{safe}' is larger than {MaxFileBytes / (1024 * 1024)} MB.");
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }

            await _records.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if ((await ReadAllAsync(chat, ct).ConfigureAwait(false)).Count(f => !f.Sent) >= ChatFileLimits.PerMessage)
                    throw new ChatFileException($"A message can have up to {ChatFileLimits.PerMessage} files.");
                var file = new ChatFile(id, safe, size, DateTimeOffset.UtcNow, userId, []);
                await WriteAsync(chat, file, ct).ConfigureAwait(false);
                kept = true;
                return file;
            }
            finally
            {
                _records.Release();
            }
        }
        finally
        {
            if (!kept)
                Directory.Delete(folder, recursive: true);
        }
    }

    public async Task<IReadOnlyList<ChatFile>> ListAsync(string sessionId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        return await ReadAllAsync(ChatFolder(sessionId), ct).ConfigureAwait(false);
    }

    public async Task<Stream?> OpenAsync(string sessionId, string fileId, CancellationToken ct = default)
    {
        var file = (await ListAsync(sessionId, ct).ConfigureAwait(false)).FirstOrDefault(f => f.Id == fileId);
        return file is null ? null : File.OpenRead(PathOf(sessionId, file));
    }

    public async Task<bool> RemoveAsync(string sessionId, string fileId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        await _records.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var chat = ChatFolder(sessionId);
            var file = (await ReadAllAsync(chat, ct).ConfigureAwait(false)).FirstOrDefault(f => f.Id == fileId);
            if (file is null)
                return false;
            if (file.Sent)
                throw new ChatFileException("A file that has been sent stays with its chat.");
            File.Delete(Path.Combine(chat, file.Id + ".json"));
            Directory.Delete(Path.Combine(chat, file.Id), recursive: true);
            return true;
        }
        finally
        {
            _records.Release();
        }
    }

    /// <summary>Where a file of a chat is on disk.</summary>
    public string PathOf(string sessionId, ChatFile file)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(file);
        return Path.Combine(ChatFolder(sessionId), file.Id, file.Name);
    }

    /// <summary>Records that these files went with a message. Ids the chat does not have are ignored.</summary>
    public async Task MarkSentAsync(string sessionId, IEnumerable<string> fileIds, string messageId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        var wanted = fileIds.ToHashSet(StringComparer.Ordinal);
        await _records.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var chat = ChatFolder(sessionId);
            foreach (var file in await ReadAllAsync(chat, ct).ConfigureAwait(false))
            {
                if (wanted.Contains(file.Id))
                    await WriteAsync(chat, file with { MessageIds = [.. file.MessageIds, messageId] }, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _records.Release();
        }
    }

    /// <summary>Removes every file of a chat. Called when the chat is deleted.</summary>
    public void DeleteChat(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        var chat = ChatFolder(sessionId);
        if (Directory.Exists(chat))
            Directory.Delete(chat, recursive: true);
    }

    /// <summary>Removes every chat's files. Called when all chats are deleted.</summary>
    public void DeleteAll()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    /// <summary>
    /// The chat's folder. Named by a digest, so that no session id can name a path, and two ids that differ only in
    /// case stay apart on a disk that ignores case. A "::provider" suffix is the same chat.
    /// </summary>
    private string ChatFolder(string sessionId)
    {
        var cut = sessionId.IndexOf("::", StringComparison.Ordinal);
        var chat = cut < 0 ? sessionId : sessionId[..cut];
        return Path.Combine(_root, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(chat))));
    }

    private static string SafeName(string? name)
    {
        // Either slash separates folders, whatever this computer uses: the name came from another one.
        var last = (name ?? string.Empty).Split('/', '\\')[^1];
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string([.. last.Select(c => char.IsControl(c) || invalid.Contains(c) || "<>:\"|?*".Contains(c, StringComparison.Ordinal) ? '_' : c)])
            .Trim().TrimEnd('.');
        if (safe.Length == 0)
            return "file";
        if (safe.Length <= 120)
            return safe;
        var extension = Path.GetExtension(safe);
        return extension.Length is > 0 and <= 20 ? safe[..(120 - extension.Length)] + extension : safe[..120];
    }

    private static async Task<List<ChatFile>> ReadAllAsync(string chat, CancellationToken ct)
    {
        var files = new List<ChatFile>();
        if (!Directory.Exists(chat))
            return files;
        foreach (var record in Directory.EnumerateFiles(chat, "*.json"))
        {
            var text = await File.ReadAllTextAsync(record, ct).ConfigureAwait(false);
            if (JsonSerializer.Deserialize<ChatFile>(text) is { } file)
                files.Add(file);
        }

        return [.. files.OrderBy(f => f.AddedAt).ThenBy(f => f.Id, StringComparer.Ordinal)];
    }

    /// <summary>Written beside and moved into place, so that a reader never sees half a record.</summary>
    private static async Task WriteAsync(string chat, ChatFile file, CancellationToken ct)
    {
        var path = Path.Combine(chat, file.Id + ".json");
        await File.WriteAllTextAsync(path + ".new", JsonSerializer.Serialize(file), ct).ConfigureAwait(false);
        File.Move(path + ".new", path, overwrite: true);
    }
}
