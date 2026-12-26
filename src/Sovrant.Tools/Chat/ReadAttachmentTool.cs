using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Runtime.ChatFiles;

namespace Sovrant.Tools.Chat;

/// <summary>Reads a file attached to the chat (Phase 146 step 2). See <see cref="AttachedFiles"/>.</summary>
public sealed class ReadAttachmentTool : ITool
{
    public ToolDefinition Definition => AttachedFiles.Definition;

    public Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default) => AttachedFiles.ReadAsync(input, ct);
}
