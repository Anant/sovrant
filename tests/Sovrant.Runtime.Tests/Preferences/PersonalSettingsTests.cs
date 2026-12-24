using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Config;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Preferences;

/// <summary>Phase 158 — what a person sets for themselves in Settings: their name and their chat defaults.</summary>
public sealed class PersonalSettingsTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_personal_{Guid.NewGuid():N}.db");
    private readonly SqliteStorageProvider _provider;
    private readonly SqliteUserPreferenceStore _prefs;
    private readonly SqliteWorkspaceSettingsStore _settings;

    public PersonalSettingsTests()
    {
        _provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath);
        _provider.InitializeAsync().GetAwaiter().GetResult();
        _prefs = new SqliteUserPreferenceStore(_provider);
        _settings = new SqliteWorkspaceSettingsStore(_provider);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        if (File.Exists(_dbPath)) try { File.Delete(_dbPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp file still held */ }
    }

    private Task<ChatDefaults> LoadAsync(string user = "sam@example.com", WebSearchOptions? install = null) =>
        ChatDefaults.LoadAsync(user, _prefs, _settings, install);

    [Theory]
    [InlineData("  Alex   Morgan ", "Alex Morgan")]
    [InlineData("Alex\r\nMorgan", "Alex Morgan")]
    [InlineData("Al\u202Eex\u200B", "Alex")] // right-to-left override and zero-width space can disguise a name
    [InlineData("José 🎉", "José 🎉")]
    [InlineData(" \t ", "")]
    [InlineData(null, "")]
    public void AName_IsOneCleanLine(string? typed, string kept) => Assert.Equal(kept, PersonName.Clean(typed));

    [Fact]
    public void AName_IsCutToTheLimit_NeverInsideACharacter()
    {
        Assert.Equal(PersonName.MaxLength, PersonName.Clean(new string('a', 200)).Length);
        var cut = PersonName.Clean(new string('a', PersonName.MaxLength - 1) + "🎉");
        Assert.Equal(new string('a', PersonName.MaxLength - 1), cut);
    }

    [Fact]
    public async Task TheName_ReplacesTheEmails_AndTeammatesStillSeeTheEmail()
    {
        Assert.Equal("sam", await PersonName.GetAsync(_prefs, "sam@example.com"));
        Assert.Equal("sam@example.com", await PersonName.LabelAsync(_prefs, "sam@example.com"));

        Assert.Equal("Sam Lee", await PersonName.SetAsync(_prefs, "sam@example.com", " Sam  Lee "));

        Assert.Equal("Sam Lee", await PersonName.GetAsync(_prefs, "sam@example.com"));
        var label = await PersonName.LabelAsync(_prefs, "sam@example.com");
        Assert.Equal("Sam Lee (sam@example.com)", label);
        Assert.Equal("Sam Lee", PersonName.FromLabel(label));
        Assert.Null(await PersonName.GetChosenAsync(_prefs, "priya@example.com"));

        await PersonName.SetAsync(_prefs, "sam@example.com", "  ");
        Assert.Equal("sam", await PersonName.GetAsync(_prefs, "sam@example.com"));
    }

    [Fact]
    public async Task ChatDefaults_AreEachPersonsOwn()
    {
        await ChatDefaults.SaveMaxTokensAsync(_prefs, "sam@example.com", 4096);
        await _prefs.SetAsync("sam@example.com", UserPreferenceKeys.WebSearch, "Off");
        await _prefs.SetAsync("sam@example.com", UserPreferenceKeys.IntentCheck, "false");

        Assert.Equal(new ChatDefaults(4096, WebSearchBackend.Off, false), await LoadAsync());
        Assert.Equal(new ChatDefaults(null, null, true), await LoadAsync("priya@example.com"));
    }

    [Fact]
    public async Task ChatDefaults_AnAdminsValueForTheInstall_Wins()
    {
        await ChatDefaults.SaveMaxTokensAsync(_prefs, "sam@example.com", 64_000);
        await _prefs.SetAsync("sam@example.com", UserPreferenceKeys.WebSearch, "Brave");
        await _settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.GeneralMaxTokens, "8000");
        await _settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.GeneralWebSearchBackend, "Native");

        Assert.Equal(new ChatDefaults(8000, WebSearchBackend.Native, true, MaxTokensSetByAdmin: true, WebSearchSetByAdmin: true), await LoadAsync());
    }

    [Fact]
    public async Task WebSearch_SwitchedOffForTheInstall_CannotBeTurnedBackOn()
    {
        await _prefs.SetAsync("sam@example.com", UserPreferenceKeys.WebSearch, "Brave");

        var defaults = await LoadAsync(install: new WebSearchOptions { Backend = WebSearchBackend.Off });

        Assert.Equal(WebSearchBackend.Off, defaults.WebSearch);
        Assert.True(defaults.WebSearchSetByAdmin);
    }

    [Theory]
    [InlineData(5, ChatDefaults.MinTokens)]
    [InlineData(4096, 4096)]
    [InlineData(9_000_000, ChatDefaults.MaxTokensLimit)]
    public async Task MaxTokens_StayInTheOfferedRange(int typed, int kept)
    {
        Assert.Equal(kept, await ChatDefaults.SaveMaxTokensAsync(_prefs, "sam@example.com", typed));
        Assert.Equal(kept, (await LoadAsync()).MaxTokens);
    }

    [Fact]
    public async Task DamagedValues_FallBackToTheInstallsDefaults()
    {
        await _prefs.SetAsync("sam@example.com", UserPreferenceKeys.MaxTokens, "lots");
        await _prefs.SetAsync("sam@example.com", UserPreferenceKeys.WebSearch, "99");

        Assert.Equal(new ChatDefaults(null, null, true), await LoadAsync());
    }

    [Fact]
    public void OnlySomeoneInCharge_IsOfferedNeverAsk()
    {
        Assert.Contains(PermissionMode.BypassPermissions, PermissionModeText.Choices(mayTurnQuestionsOff: true));
        Assert.DoesNotContain(PermissionMode.BypassPermissions, PermissionModeText.Choices(mayTurnQuestionsOff: false));
    }

    [Fact]
    public void About_ShowsAPlainVersion_AndWhereTheDataIs()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+", InstallInfo.Version);
        Assert.DoesNotContain("+", InstallInfo.Version, StringComparison.Ordinal);

        Assert.EndsWith(".sovrant", Assert.Single(InstallInfo.DataFolders(new BootstrapConfig())), StringComparison.Ordinal);
        var data = Path.Combine(Path.GetTempPath(), "sovrant-db");
        var files = Path.Combine(Path.GetTempPath(), "sovrant-files");
        Assert.Equal([data, files], InstallInfo.DataFolders(new BootstrapConfig { DbPath = Path.Combine(data, "s.db"), ArtifactsRoot = files }));
    }
}
