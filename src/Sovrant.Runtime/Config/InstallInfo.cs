using System.Reflection;

namespace Sovrant.Runtime.Config;

/// <summary>Phase 158: what About in Settings says about this install.</summary>
public static class InstallInfo
{
    /// <summary>The version people know, without the build's commit suffix.</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>
    /// Where this install keeps its database and files. One folder normally; the database's folder and the files' folder
    /// when <c>SOVRANT_DB_PATH</c> or <c>SOVRANT_ARTIFACTS_ROOT</c> moves either of them.
    /// </summary>
    public static IReadOnlyList<string> DataFolders(BootstrapConfig bootstrap)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sovrant");
        var database = bootstrap.DbPath is { } db ? Path.GetDirectoryName(DisplayPath.Normalize(db)) ?? db : home;
        var files = bootstrap.ArtifactsRoot ?? home;
        return new[] { database, files }.Select(DisplayPath.Normalize).Distinct(StringComparer.Ordinal).ToList();
    }

    private static string ReadVersion()
    {
        var assembly = typeof(InstallInfo).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "unknown";
        return version.Split('+')[0];
    }
}
