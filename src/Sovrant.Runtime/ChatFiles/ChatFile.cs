using System.Globalization;

namespace Sovrant.Runtime.ChatFiles;

/// <summary>A file a person attached to a chat (Phase 146 step 2). It belongs to the chat and goes when the chat does.</summary>
/// <param name="Id">The file's id within its chat.</param>
/// <param name="Name">Its name, without any folder.</param>
/// <param name="Size">Its size in bytes.</param>
/// <param name="AddedAt">When it was added.</param>
/// <param name="UserId">Who added it, or null when nobody is signed in.</param>
/// <param name="MessageIds">The messages it was sent with; empty while it waits to be sent.</param>
public sealed record ChatFile(string Id, string Name, long Size, DateTimeOffset AddedAt, string? UserId, IReadOnlyList<string> MessageIds)
{
    /// <summary>Whether it has gone with a message.</summary>
    public bool Sent => MessageIds.Count > 0;

    /// <summary>A size as people read it.</summary>
    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
    };
}

/// <summary>Why a file could not be added or removed, in words for the person.</summary>
public sealed class ChatFileException : Exception
{
    public ChatFileException() { }

    public ChatFileException(string message) : base(message) { }

    public ChatFileException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The files attached to chats, here or on the Server this app is connected to.</summary>
public interface IChatFiles
{
    /// <summary>The largest file that can be attached, in bytes.</summary>
    long MaxFileBytes { get; }

    /// <summary>Adds a file to a chat, waiting to be sent.</summary>
    /// <exception cref="ChatFileException">The file is too large, or too many are waiting.</exception>
    Task<ChatFile> AddAsync(string sessionId, string name, Stream content, string? userId, CancellationToken ct = default);

    /// <summary>A chat's files, oldest first.</summary>
    Task<IReadOnlyList<ChatFile>> ListAsync(string sessionId, CancellationToken ct = default);

    /// <summary>A file's content, or null when the chat has no such file.</summary>
    Task<Stream?> OpenAsync(string sessionId, string fileId, CancellationToken ct = default);

    /// <summary>Removes a file that was not sent yet. False when the chat has no such file.</summary>
    /// <exception cref="ChatFileException">The file has been sent.</exception>
    Task<bool> RemoveAsync(string sessionId, string fileId, CancellationToken ct = default);
}

/// <summary>Limits on attached files.</summary>
public static class ChatFileLimits
{
    /// <summary>Files one message can carry, and so also the files that can wait to be sent in one chat.</summary>
    public const int PerMessage = 10;

    /// <summary>The largest file, unless the admin sets a smaller size.</summary>
    public const long MaxBytes = 25 * 1024 * 1024;

    /// <summary>Environment variable with which an admin lowers the size, in whole megabytes.</summary>
    public const string MaxMegabytesVariable = "SOVRANT_CHAT_FILE_MAX_MB";

    /// <summary>The size in force: <see cref="MaxBytes"/>, or less when the admin says so.</summary>
    public static long FromEnvironment() =>
        long.TryParse(Environment.GetEnvironmentVariable(MaxMegabytesVariable), out var mb) && mb > 0
            ? Math.Min(mb, MaxBytes / (1024 * 1024)) * 1024 * 1024
            : MaxBytes;
}

/// <summary>Which files of a chat an app running the runtime itself shows to the person signed in to it.</summary>
public static class ChatFileVisibility
{
    /// <summary>
    /// Every file in their own chat, none in someone else's, and in a chat with no message yet (which has no owner)
    /// only what they added.
    /// </summary>
    public static IReadOnlyList<ChatFile> For(IReadOnlyList<ChatFile> files, string? chatOwner, string? userId)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (chatOwner is null)
            return [.. files.Where(f => f.UserId is null || string.Equals(f.UserId, userId, StringComparison.Ordinal))];
        return string.Equals(chatOwner, userId, StringComparison.Ordinal) ? files : [];
    }
}
