using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Hooks;
using Sovrant.Runtime.Memory;
using Sovrant.Runtime.Session;
using Sovrant.Api.Capabilities;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Conversation;

// Saving long code blocks as artifacts when the model pasted them into its reply.
public sealed partial class ConversationRuntime
{
    private static int LongestFencedBlockLines(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var longest = 0;
        var inFence = false;
        var current = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimStart();
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                if (inFence)
                {
                    if (current > longest) longest = current;
                    current = 0;
                    inFence = false;
                }
                else
                {
                    inFence = true;
                    current = 0;
                }
                continue;
            }
            if (inFence) current++;
        }
        // Unclosed fence — still count what we accumulated.
        if (inFence && current > longest) longest = current;
        return longest;
    }

    private bool HostToolsAvailable()
    {
        var defs = _toolRegistry.GetDefinitions();
        for (var i = 0; i < defs.Count; i++)
            if (defs[i].Name is "Read" or "Bash" or "PowerShell") return true;
        return false;
    }

    private bool ArtifactToolRegistered()
    {
        var defs = _toolRegistry.GetDefinitions();
        for (var i = 0; i < defs.Count; i++)
            if (defs[i].Name == "Artifact") return true;
        return false;
    }

    // Language tag → file extension map for auto-saved artifacts.
    private static readonly Dictionary<string, string> s_langToExt =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["python"] = "py", ["py"] = "py",
            ["javascript"] = "js", ["js"] = "js",
            ["typescript"] = "ts", ["ts"] = "ts",
            ["csharp"] = "cs", ["cs"] = "cs", ["c#"] = "cs",
            ["java"] = "java",
            ["go"] = "go",
            ["rust"] = "rs", ["rs"] = "rs",
            ["cpp"] = "cpp", ["c++"] = "cpp",
            ["c"] = "c",
            ["ruby"] = "rb", ["rb"] = "rb",
            ["php"] = "php",
            ["swift"] = "swift",
            ["kotlin"] = "kt",
            ["shell"] = "sh", ["bash"] = "sh", ["sh"] = "sh",
            ["powershell"] = "ps1", ["ps1"] = "ps1",
            ["sql"] = "sql",
            ["html"] = "html",
            ["css"] = "css",
            ["json"] = "json",
            ["yaml"] = "yaml", ["yml"] = "yaml",
            ["toml"] = "toml",
            ["xml"] = "xml",
            ["markdown"] = "md", ["md"] = "md",
        };

    private static string LangToExt(string lang) =>
        s_langToExt.TryGetValue(lang.Trim(), out var ext) ? ext : "txt";

    /// <summary>
    /// Extracts fenced code blocks at or above <paramref name="threshold"/> lines.
    /// Returns (language, content) pairs in order of appearance.
    /// </summary>
    private static List<(string Language, string Content)> ExtractLongFencedBlocks(string text, int threshold)
    {
        var result = new List<(string, string)>();
        var lines = text.Split('\n');
        var inFence = false;
        var lang = string.Empty;
        var buf = new System.Text.StringBuilder();

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimStart();
            if (!inFence && line.StartsWith("```", StringComparison.Ordinal))
            {
                lang = line[3..].Trim();
                inFence = true;
                buf.Clear();
            }
            else if (inFence && line.StartsWith("```", StringComparison.Ordinal))
            {
                var content = buf.ToString();
                var lineCount = content.Split('\n').Length;
                if (lineCount >= threshold)
                    result.Add((lang, content.TrimEnd()));
                inFence = false;
                lang = string.Empty;
                buf.Clear();
            }
            else if (inFence)
            {
                buf.Append(rawLine).Append('\n');
            }
        }

        // Unclosed fence — include if long enough.
        if (inFence)
        {
            var content = buf.ToString();
            if (content.Split('\n').Length >= threshold)
                result.Add((lang, content.TrimEnd()));
        }

        return result;
    }

    /// <summary>
    /// Auto-saves long fenced code blocks that bypassed the Artifact tool and
    /// yields <see cref="RuntimeEvent.ArtifactWritten"/> events for each saved block.
    /// </summary>
    private async IAsyncEnumerable<RuntimeEvent> AutoSaveFencedBlocksAsync(
        string assistantText,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var blocks = ExtractLongFencedBlocks(assistantText, ContentDisciplineFenceThreshold);
        if (blocks.Count == 0 || _artifactStore == null) yield break;

        var events = await CollectAutoSaveEventsAsync(blocks, ct).ConfigureAwait(false);
        foreach (var ev in events)
            yield return ev;
    }

    private async Task<List<RuntimeEvent>> CollectAutoSaveEventsAsync(
        List<(string Language, string Content)> blocks,
        CancellationToken ct)
    {
        var result = new List<RuntimeEvent>();
        if (_artifactStore == null) return result;

        var resolvedUserId = _ownerUserId is { Length: > 0 } u ? u : WorkspaceIdentity.CurrentUserId;
        var chat = await LibraryChatAsync(ct).ConfigureAwait(false);
        var filed = chat is { ProjectId: not null } ? chat : null;
        var workspaceId = filed?.WorkspaceId
            ?? Environment.GetEnvironmentVariable("SOVRANT_WORKSPACE_ID")
            ?? WorkspaceIdentity.DefaultPersonalFor(resolvedUserId);
        var projectId = filed?.ProjectId
            ?? Environment.GetEnvironmentVariable("SOVRANT_PROJECT_ID")
            ?? ArtifactScope.DefaultProjectId;

        var scope = new ArtifactScope
        {
            WorkspaceId = workspaceId,
            ProjectId = projectId,
            RunId = _sessionId,
        };

        ArtifactHandle? handle = null;
        var counter = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var (lang, content) in blocks)
        {
            try
            {
                handle ??= await _artifactStore.CreateRunScopeAsync(scope, ct).ConfigureAwait(false);

                var ext = LangToExt(lang);
                counter.TryGetValue(ext, out var idx);
                counter[ext] = idx + 1;
                var fileName = idx == 0 ? $"output.{ext}" : $"output_{idx}.{ext}";

                using var stream = new System.IO.MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
                await _artifactStore.WriteAsync(handle, fileName, stream, "text/plain", ct).ConfigureAwait(false);
                var accessUrl = await _artifactStore.GetAccessUrlAsync(handle, fileName, TimeSpan.FromDays(1), ct).ConfigureAwait(false);

                var format = string.IsNullOrEmpty(lang) ? ext : lang;
                result.Add(new RuntimeEvent.ArtifactWritten(
                    Path: fileName,
                    Format: format,
                    SizeBytes: stream.Length,
                    AccessUrl: accessUrl,
                    RunId: _sessionId,
                    WorkspaceId: workspaceId,
                    ProjectId: projectId));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogAutoSaveFailed(_logger, ex, _sessionId);
            }
        }

        return result;
    }
}
