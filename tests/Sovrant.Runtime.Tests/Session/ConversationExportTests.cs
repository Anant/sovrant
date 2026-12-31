using System.Text.Json;
using Sovrant.Runtime.Session;

namespace Sovrant.Runtime.Tests.Session;

public sealed class ConversationExportTests
{
    private static readonly SessionEntry[] Chat =
    [
        new("u", DateTimeOffset.UtcNow, "user", "Deploy with password = \"hunter2hunter2\""),
        new("t", DateTimeOffset.UtcNow, "tool_result", "``` inside a result") { ToolName = "Bash" },
        new("a", DateTimeOffset.UtcNow, "assistant", "Done.") { Model = "test-model" },
    ];

    [Fact]
    public void Markdown_Leaves_Out_Work_Unless_Asked_And_Removes_Passwords()
    {
        var file = ConversationExport.Write("Release", Chat, ExportFormat.Markdown, includeWork: false);

        Assert.StartsWith("# Release", file, StringComparison.Ordinal);
        Assert.Contains("## You", file, StringComparison.Ordinal);
        Assert.Contains("## Sovrant (test-model", file, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", file, StringComparison.Ordinal);
        Assert.DoesNotContain("inside a result", file, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_With_Work_Fences_Results_That_Hold_Fences()
    {
        var file = ConversationExport.Write("Release", Chat, ExportFormat.Markdown, includeWork: true);

        Assert.Contains("````", file, StringComparison.Ordinal);
        Assert.Contains("### Bash", file, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_Lists_Every_Message_Through_The_Sanitizer()
    {
        var file = ConversationExport.Write("Release", Chat, ExportFormat.Json, includeWork: false,
            sanitize: text => text.Replace("Done.", "[clean]", StringComparison.Ordinal));

        using var doc = JsonDocument.Parse(file);
        var messages = doc.RootElement.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("[clean]", messages[1].GetProperty("content").GetString());
    }

    [Theory]
    [InlineData("Release notes: v2/3?", "Release-notes-v2-3.md")]
    [InlineData("../..", "conversation.md")]
    [InlineData(null, "conversation.md")]
    public void The_File_Name_Comes_From_The_Title(string? title, string expected) =>
        Assert.Equal(expected, ConversationExport.FileName(title, ExportFormat.Markdown));

    [Fact]
    public void A_Reply_That_Wrote_Or_Ran_Something_Says_So()
    {
        SessionEntry[] entries =
        [
            new("u", DateTimeOffset.UtcNow, "user", "go"),
            new("r", DateTimeOffset.UtcNow, "tool_result", "x") { ToolName = "Read" },
            new("w", DateTimeOffset.UtcNow, "tool_result", "x") { ToolName = "Write" },
            new("u2", DateTimeOffset.UtcNow, "user", "run"),
            new("b", DateTimeOffset.UtcNow, "tool_result", "x") { ToolName = "Bash" },
        ];

        Assert.Equal("This reply changed files.", ReplyChanges.Describe(entries, "u"));
        Assert.Equal("Sovrant changed files and ran commands after this message.", ReplyChanges.Describe(entries, "u", andLater: true));
        Assert.Null(ReplyChanges.Describe(entries.Take(2).ToList(), "u"));
    }
}
