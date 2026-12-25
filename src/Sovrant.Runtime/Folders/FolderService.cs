using System.Text.Json;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Folders;

/// <summary>
/// <see cref="IFolderService"/> over the project configuration, the user preferences and the remembered approvals.
/// </summary>
internal sealed class FolderService(
    IProjectService projects,
    IUserPreferenceStore preferences,
    IRememberedApprovalStore approvals,
    ISessionStore sessions,
    ILiveSettings<GovernanceConfig> governance,
    Tools.IHostToolPolicy? host = null) : IFolderService
{
    private readonly FolderWriters _writers = new();

    public event EventHandler? Changed;

    // A host tool policy is registered exactly where many people share one machine: Web and Server.
    public bool ServerManaged => host is not null;

    public IDisposable? BeginReply(string? sessionId) =>
        ServerManaged && !string.IsNullOrEmpty(sessionId) ? _writers.BeginReply(sessionId) : null;

    public bool TryHold(string sessionId, string folder) => !ServerManaged || _writers.TryHold(sessionId, folder);

    public async Task<ChatFolders> GetForChatAsync(string? userId, string? sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(sessionId))
            userId = await sessions.GetOwnerAsync(sessionId, ct).ConfigureAwait(false);
        var projectId = await GetProjectIdAsync(sessionId, ct).ConfigureAwait(false);
        if (ServerManaged)
            return Assigned(projectId, userId) with { UserId = string.IsNullOrEmpty(userId) ? null : userId };
        var folders = !string.IsNullOrEmpty(projectId) ? await GetAsync(FolderOwner.Project, projectId, ct).ConfigureAwait(false)
            : !string.IsNullOrEmpty(userId) ? await GetAsync(FolderOwner.Person, userId, ct).ConfigureAwait(false)
            : new ChatFolders(FolderOwner.Person, null, [], [], null, AsksFirst: false);
        folders = folders with { UserId = string.IsNullOrEmpty(userId) ? null : userId };
        if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(userId))
            return folders;

        var added = (await approvals.ListAsync(userId, sessionId, ct).ConfigureAwait(false))
            .Where(a => a.Kind == RememberedApprovalKind.Folder).Select(a => a.Value).ToList();
        return folders with
        {
            AddedForChat = added,
            SaveHere = folders.SaveHere ?? added.FirstOrDefault(),
            // Naming folders for one conversation means "these", also where nothing else was set.
            AsksFirst = folders.AsksFirst || added.Count > 0,
        };
    }

    private async Task<string?> GetProjectIdAsync(string? sessionId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(sessionId))
            return null;
        try
        {
            return await sessions.GetProjectIdAsync(sessionId, ct).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return null; // This storage has no conversations in projects.
        }
    }

    public async Task<ChatFolders> GetAsync(FolderOwner owner, string ownerId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(ownerId);
        if (ServerManaged)
            return owner == FolderOwner.Project ? Assigned(ownerId, null) : Assigned(null, ownerId);

        var values = await GetValuesAsync(owner, ownerId, ct).ConfigureAwait(false);
        var stored = values.GetValueOrDefault(FolderKeys.Folders);
        var listed = Parse(stored);
        var saveHere = values.GetValueOrDefault(FolderKeys.SaveHere);
        return new ChatFolders(
            owner,
            owner == FolderOwner.Project ? ownerId : null,
            listed,
            [],
            saveHere is not null && listed.Contains(saveHere) ? saveHere : null,
            // Once a list was used, emptying it means "ask", not "anywhere".
            AsksFirst: !string.IsNullOrEmpty(stored));
    }

    /// <summary>What the admin gave this project or person, without anything that is no longer a code folder.</summary>
    private ChatFolders Assigned(string? projectId, string? userId)
    {
        var owner = string.IsNullOrEmpty(projectId) ? FolderOwner.Person : FolderOwner.Project;
        var grant = governance.Current.CodeFolderUse?.For(projectId, userId) ?? new CodeFolderGrant([]);
        List<string> listed = [.. grant.Folders.Where(IsInCodeFolder)];
        return new ChatFolders(
            owner,
            owner == FolderOwner.Project ? projectId : null,
            listed,
            [],
            grant.NewFiles is { } target && listed.Contains(target) ? target : null,
            AsksFirst: true);
    }

    private bool IsInCodeFolder(string folder) =>
        FindProblem(folder) is null
        && CodeFolders.IsInside(governance.Current.AllowedLocations, folder);

    private Task<IReadOnlyDictionary<string, string>> GetValuesAsync(FolderOwner owner, string ownerId, CancellationToken ct) =>
        owner == FolderOwner.Project ? projects.GetConfigAsync(ownerId, ct) : preferences.GetAllAsync(ownerId, ct);

    public async Task<IReadOnlyList<string>> GetOwnListAsync(FolderOwner owner, string ownerId, CancellationToken ct = default) =>
        Parse((await GetValuesAsync(owner, ownerId, ct).ConfigureAwait(false)).GetValueOrDefault(FolderKeys.Folders));

    public Task DismissOwnListAsync(FolderOwner owner, string ownerId, IReadOnlyList<string> keep, CancellationToken ct = default) =>
        SaveAsync(owner, ownerId, [.. keep], null, ct);

    private const string AdminOnly = "Only an admin can change folders on this server, in Governance.";

    public async Task<string?> AddAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (ServerManaged)
            return AdminOnly;
        if (FindProblem(folder) is { } problem)
            return problem;

        var current = await GetAsync(owner, ownerId, ct).ConfigureAwait(false);
        var path = Clean(folder);
        if (!current.Listed.Contains(path))
            await SaveAsync(owner, ownerId, [.. current.Listed, path], current.SaveHere ?? path, ct).ConfigureAwait(false);
        return null;
    }

    public async Task<string?> SetAsync(FolderOwner owner, string ownerId, IReadOnlyList<string> folders, string? saveHere, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (ServerManaged)
            return AdminOnly;
        if (folders.Select(FindProblem).FirstOrDefault(p => p is not null) is { } problem)
            return problem;

        List<string> cleaned = [.. folders.Select(Clean).Distinct(StringComparer.Ordinal)];
        var target = string.IsNullOrWhiteSpace(saveHere) ? cleaned.FirstOrDefault() : Clean(saveHere);
        if (target is not null && !cleaned.Contains(target))
            return "Save here must be one of the folders.";
        await SaveAsync(owner, ownerId, cleaned, target, ct).ConfigureAwait(false);
        return null;
    }

    public async Task RemoveAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default)
    {
        if (ServerManaged)
            return;
        var current = await GetAsync(owner, ownerId, ct).ConfigureAwait(false);
        await SaveAsync(owner, ownerId, [.. current.Listed.Where(f => f != folder)],
            current.SaveHere == folder ? null : current.SaveHere, ct).ConfigureAwait(false);
    }

    public async Task<string?> SetSaveHereAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default)
    {
        if (ServerManaged)
            return AdminOnly;
        var current = await GetAsync(owner, ownerId, ct).ConfigureAwait(false);
        if (!current.Listed.Contains(folder))
            return "Add the folder to the list first.";
        await SaveAsync(owner, ownerId, current.Listed, folder, ct).ConfigureAwait(false);
        return null;
    }

    public async Task<string?> AddForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        if (ServerManaged)
            return AdminOnly;
        if (FindProblem(folder) is { } problem)
            return problem;
        await approvals.AddAsync(userId, sessionId, RememberedApprovalKind.Folder, Clean(folder), ct: ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public async Task RemoveForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default)
    {
        if (ServerManaged)
            return;
        var added = await approvals.ListAsync(userId, sessionId, ct).ConfigureAwait(false);
        foreach (var approval in added.Where(a => a.Kind == RememberedApprovalKind.Folder && a.Value == folder))
            await approvals.RevokeAsync(userId, approval.Id, ct).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> CanEditAsync(FolderOwner owner, string ownerId, string userId, CancellationToken ct = default) =>
        !ServerManaged && (owner == FolderOwner.Person
            ? ownerId == userId
            : ProjectAccessRules.IsLead(await projects.ListMembersAsync(ownerId, ct).ConfigureAwait(false), userId));

    public Task<string?> GetProblemAsync(string folder, CancellationToken ct = default) => Task.FromResult(FindProblem(folder));

    public Task<string?> SuggestAsync(string? projectName = null, CancellationToken ct = default) => Task.FromResult(FindSuggestion(projectName));

    public Task<string?> DescribeAdminLimitAsync(CancellationToken ct = default) => Task.FromResult(FolderWording.AdminLimit(governance.Current));

    private string? FindProblem(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var path = folder.Trim();
        if (path.Contains('*', StringComparison.Ordinal))
            return "Choose one folder, without *.";
        if (FolderRules.GetLocationProblem(path) is not null)
            return $"'{path}' is not a full path. Start it with a drive or a slash.";

        var check = FolderRules.Check(governance.Current, path);
        return check.Outcome switch
        {
            FolderOutcome.Allowed => null,
            FolderOutcome.SystemFolder => "That is a system folder. The computer needs it to run, so Sovrant does not work there.",
            _ => $"That folder is {check.Reason}. An admin set this limit in Governance.",
        };
    }

    private string? FindSuggestion(string? projectName)
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrEmpty(documents))
            documents = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");

        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat((projectName ?? string.Empty).Where(c => !invalid.Contains(c) && c is not ('/' or '\\' or ':' or '*'))).Trim(' ', '.');
        var folder = Path.Combine(documents, name.Length == 0 ? "Sovrant" : name);
        return FindProblem(folder) is null ? folder : null;
    }

    private async Task SaveAsync(FolderOwner owner, string ownerId, IReadOnlyList<string> folders, string? saveHere, CancellationToken ct)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [FolderKeys.Folders] = JsonSerializer.Serialize(folders),
            [FolderKeys.SaveHere] = saveHere ?? string.Empty,
        };
        if (owner == FolderOwner.Project)
        {
            await projects.SetConfigAsync(ownerId, values, ct).ConfigureAwait(false);
        }
        else
        {
            foreach (var (key, value) in values)
                await preferences.SetAsync(ownerId, key, value, ct).ConfigureAwait(false);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Clean(string folder)
    {
        var path = FolderPath.ExpandHome(folder.Trim());
        return path.Length > 3 ? path.TrimEnd('/', '\\') : path;
    }

    private static List<string> Parse(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(stored) ?? [];
        }
        catch (JsonException)
        {
            return []; // Still "ask first": a damaged list must not open everything.
        }
    }
}

/// <summary>Keys in the project configuration and the user preferences.</summary>
public static class FolderKeys
{
    /// <summary>JSON array of folders. An empty array means "ask first"; no value means no limit.</summary>
    public const string Folders = "folders.on_disk";

    /// <summary>Which of the folders new files go to.</summary>
    public const string SaveHere = "folders.save_here";
}
