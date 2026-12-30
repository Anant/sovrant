using System.Text.Json;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Folders;

/// <summary><see cref="ICodeFolderAdmin"/> over the governance settings.</summary>
internal sealed class CodeFolderAdmin(
    IWorkspaceSettingsStore settings, LiveSettingsRegistry live, IWorkspaceService workspaces, IProjectService projects) : ICodeFolderAdmin
{
    public async Task<CodeFolderSettings> GetAsync(CancellationToken ct = default)
    {
        var config = GovernanceConfig.Load(settings);
        var known = new List<CodeFolderProject>();
        foreach (var workspace in await workspaces.ListAllAsync(ct).ConfigureAwait(false))
        {
            known.AddRange((await projects.ListAsync(workspace.WorkspaceId, ct: ct).ConfigureAwait(false))
                .Select(p => new CodeFolderProject(p.ProjectId, p.Name)));
        }

        return new CodeFolderSettings(
            [.. config.AllowedLocations.Select(l => new CodeFolderLocation(l, CodeFolders.IsGitCheckout(l)))],
            config.CodeFolderUse ?? new(),
            known);
    }

    public async Task<string?> SaveAsync(IReadOnlyList<string> folders, CodeFolderUse use, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(use);
        List<string> locations = [.. folders.Select(f => f?.Trim() ?? string.Empty).Where(f => f.Length > 0).Distinct(StringComparer.Ordinal)];
        if (locations.Select(FolderRules.GetLocationProblem).FirstOrDefault(p => p is not null) is { } location)
            return location;

        var config = GovernanceConfig.Load(settings);
        var before = Granted(config.CodeFolderUse ?? new()).ToHashSet(StringComparer.Ordinal);
        List<string> added = [.. locations.Except(config.AllowedLocations, StringComparer.Ordinal)];
        config.AllowedLocations.Clear();
        foreach (var l in locations)
            config.AllowedLocations.Add(l);
        config.FolderLimitOff = false;

        // A system folder cannot be a code folder unless an admin made an exception for it.
        foreach (var folder in added)
        {
            if (FolderRules.Check(config, folder) is { Outcome: not FolderOutcome.Allowed } check)
                return $"'{folder}' cannot be a code folder: {check.Reason}.";
        }

        foreach (var grant in Grants(use))
        {
            if (grant.Folders is null)
                return "Name the folders.";
            if (grant.NewFiles is { } target && !grant.Folders.Contains(target))
                return "New files can only go to one of the folders.";
        }

        // Only what is added is checked: a folder given earlier may have lost its code folder, and is then not used.
        foreach (var folder in Granted(use).Where(f => !before.Contains(f)))
        {
            if (!CodeFolders.IsInside(locations, folder))
                return $"'{folder}' is not a code folder, or a folder inside one.";
            if (FolderRules.Check(config, folder) is { Outcome: not FolderOutcome.Allowed } check)
                return $"'{folder}' cannot be used: {check.Reason}.";
        }

        var ws = WorkspaceSettingsKeys.GlobalWorkspaceId;
        await settings.SetAsync(ws, WorkspaceSettingsKeys.GovernanceAllowedLocations, JsonSerializer.Serialize(locations), ct).ConfigureAwait(false);
        await settings.SetAsync(ws, WorkspaceSettingsKeys.GovernanceCodeFolderUse, JsonSerializer.Serialize(use), ct).ConfigureAwait(false);
        await settings.SetAsync(ws, WorkspaceSettingsKeys.GovernanceFolderLimitOff, "false", ct).ConfigureAwait(false);
        live.ReloadAll();
        return null;
    }

    private static IEnumerable<CodeFolderGrant> Grants(CodeFolderUse use) =>
        use.Projects.Values.Concat(use.People.Values).Concat(use.Everyone is { } everyone ? [everyone] : []);

    private static IEnumerable<string> Granted(CodeFolderUse use) => Grants(use).SelectMany(g => g.Folders ?? []);
}
