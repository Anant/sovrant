using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Tests.Storage;

/// <summary>What the built-in skills and tool guides say after every migration has run.</summary>
public sealed class BuiltInSkillTextTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_test_{Guid.NewGuid():N}.db");
    private readonly SqliteStorageProvider _provider;

    public BuiltInSkillTextTests() =>
        _provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath);

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        try { File.Delete(_dbPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp file still held */ }
    }

    [Theory]
    [InlineData("tdd-workflow", "agents", "tdd-guide")]
    [InlineData("verification-loop", "tools", "\"Verify\"")]
    [InlineData("codebase-onboard", "tools", "\"LS\"")]
    [InlineData("team-builder", "body", "`LoadTools` with group `agents`")]
    [InlineData("autonomous-loop", "body", "`LoadTools` with group `extras`")]
    [InlineData("skill-create", "body", "`LoadTools` with group `extras`")]
    [InlineData("project-flow", "body", "Never guess")]
    [InlineData("media-gen", "body", "nothing was generated")]
    [InlineData("slides", "body", "Save files with the Artifact tool")]
    [InlineData("slides", "tools", "\"Artifact\"")]
    [InlineData("CodeValidate", "tools", "\"Artifact\"")]
    public async Task Built_in_text_names_what_exists(string slug, string column, string expected)
    {
        await _provider.InitializeAsync();

        Assert.Contains(expected, Read(slug, column), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_built_in_names_a_tool_or_agent_that_does_not_exist()
    {
        await _provider.InitializeAsync();

        using var conn = ((ISqliteConnectionFactory)_provider).CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT slug FROM knowledge_pages WHERE tier = 'BuiltIn' AND kind IN ('skills', 'tools') AND (
                instr(body, 'ArtifactTool') OR instr(tools, 'ArtifactTool') OR instr(tools, 'ListDirectory')
                OR instr(agents, 'test-writer'))
            """;
        using var reader = cmd.ExecuteReader();

        Assert.False(reader.Read());
    }

    private string Read(string slug, string column)
    {
        using var conn = ((ISqliteConnectionFactory)_provider).CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT agents, tools, body FROM knowledge_pages WHERE slug = $slug AND tier = 'BuiltIn'";
        cmd.Parameters.AddWithValue("$slug", slug);
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        return reader.GetString(reader.GetOrdinal(column));
    }
}
