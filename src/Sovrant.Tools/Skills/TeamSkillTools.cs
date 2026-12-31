using System.Text;
using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Skills;
using Sovrant.Runtime.Workspaces;
using Sovrant.Tools.Library;

namespace Sovrant.Tools.Skills;

/// <summary>The built-in skills, so team skills can't take their names and chats can add them.</summary>
public sealed class RegistryBuiltInSkills(SkillRegistry registry) : IBuiltInSkills
{
    public IReadOnlyList<BuiltInSkill> All => registry.All
        .Where(s => s.Tier == "BuiltIn")
        .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
        .Select(s => new BuiltInSkill(s.Name, s.Description, s.Trigger, s.Body))
        .ToList();
}

/// <summary>Runs one script of a team skill, once an admin has allowed the skill's scripts. Always asks first.</summary>
public sealed class SkillScriptTool(ISkillService skills, ILibraryService library, ISessionStore? sessions = null) : ITool
{
    private const int TimeoutMs = 120_000;
    private const int OutputCap = 100 * 1024;

    private static readonly ToolDefinition s_definition = new("SkillScript", JsonElement.Parse("""
        {"type":"object","properties":{
          "skill":{"type":"string","description":"The skill's name."},
          "script":{"type":"string","description":"The script's path inside the skill, such as scripts/check.py."},
          "args":{"type":"array","items":{"type":"string"},"description":"Arguments for the script."}
        },"required":["skill","script"]}
        """))
    {
        Description = "Run a script that comes with one of this chat's skills. The person is asked before every run.",
    };

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var skill = input.GetStringProp("skill");
        var path = input.GetStringProp("script");
        if (await LibraryToolChat.GetAsync(library, sessions, ct).ConfigureAwait(false) is not { } chat)
            return "Error: skills aren't available here.";

        var folder = Path.Combine(Path.GetTempPath(), "sovrant-skill-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (script, files) = await skills.ScriptForChatAsync(chat, skill, path, ct).ConfigureAwait(false);
            if (Interpreter(script.Path) is not { } command)
                return "Error: Sovrant runs .py, .sh, .js and .ps1 scripts.";

            // Written out only for the run. The paths were checked when the skill was added.
            foreach (var file in files)
            {
                var target = Path.GetFullPath(Path.Combine(folder, file.Path));
                if (!target.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    return "Error: the skill holds a file outside its folder.";
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, file.Content, ct).ConfigureAwait(false);
            }

            var arguments = new List<string>(command.Prefix) { Path.Combine(folder, script.Path) };
            arguments.AddRange(input.GetStringArrayProp("args"));
            var result = await ProcessExecutor.RunAsync(command.FileName, arguments, TimeoutMs, OutputCap,
                Sovrant.Runtime.Folders.WorkingFolder.Current?.Path ?? folder, ct).ConfigureAwait(false);
            return result.Output;
        }
        catch (SkillException ex)
        {
            return "Error: " + ex.Message;
        }
        finally
        {
            try
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Couldn't remove {0}: {1}", folder, ex.Message);
            }
        }
    }

    private static (string FileName, string[] Prefix)? Interpreter(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".PY" => (OperatingSystem.IsWindows() ? "python" : "python3", []),
        ".SH" => ("bash", []),
        ".JS" or ".MJS" or ".CJS" => ("node", []),
        ".PS1" => (OperatingSystem.IsWindows() ? "powershell" : "pwsh", ["-NoProfile", "-File"]),
        _ => null,
    };
}
