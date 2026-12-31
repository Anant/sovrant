using System.Text;
using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Folders;

/// <summary>A folder's own instructions for people and agents working in it (Phase 165).</summary>
/// <param name="FileName">The file they came from.</param>
/// <param name="Text">What it says, at most <see cref="MaxBytes"/> of it.</param>
/// <param name="Cut">Whether the file is longer than that.</param>
public sealed record FolderInstructions(string FileName, string Text, bool Cut)
{
    /// <summary>The most that is read.</summary>
    public const int MaxBytes = 32 * 1024;

    private static readonly string[] Names = ["AGENTS.md", "CLAUDE.md"];

    /// <summary><c>AGENTS.md</c> at the top of the folder, or <c>CLAUDE.md</c> when there is none; null without either.</summary>
    public static FolderInstructions? Read(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var scope = new FolderScope([folder]);
        foreach (var name in Names)
        {
            var path = Path.Combine(folder, name);
            // A link that leads out of the folder is not one of its files.
            if (!File.Exists(path) || !scope.Contains(path))
                continue;
            try
            {
                using var stream = File.OpenRead(path);
                var buffer = new byte[MaxBytes + 1];
                var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                var text = Encoding.UTF8.GetString(buffer, 0, Math.Min(read, MaxBytes)).TrimStart('\uFEFF').Trim();
                return text.Length == 0 ? null : new FolderInstructions(name, text, read > MaxBytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }
}
