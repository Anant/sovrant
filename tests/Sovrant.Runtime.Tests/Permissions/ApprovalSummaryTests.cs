using System.Text.Json;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Runtime.Tests.Permissions;

public sealed class ApprovalSummaryTests
{
    private static string Summary(string json) => ApprovalSummary.For(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void ADocument_IsShownAsLabelledLines_WithoutInternalIds() =>
        Assert.Equal("Format: word\nFile name: invoice.docx\nBody:\n# Invoice\nTotal: 10",
            Summary("""{"format":"word","file_name":"invoice.docx","run_id":"r1","workspace_id":"w1","project_id":"p1","body":"# Invoice\nTotal: 10"}"""));

    [Fact]
    public void LongText_IsCutShort()
    {
        var shown = Summary($$"""{"body":"{{new string('a', 5000)}}"}""");

        Assert.EndsWith(" …", shown, StringComparison.Ordinal);
        Assert.True(shown.Length < 500);
    }
}
