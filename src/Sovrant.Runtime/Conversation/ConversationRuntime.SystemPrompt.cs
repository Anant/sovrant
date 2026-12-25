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

// Building the system prompt: capabilities, knowledge, memory files and git context.
public sealed partial class ConversationRuntime
{
    private string BuildSystemPrompt(Prompt.ICapabilityCatalog? catalog = null)
    {
        var sb = new StringBuilder(
            "You are a highly capable AI assistant with access to tools. " +
            $"You are powered by the {Model} model, served through the Sovrant runtime. " +
            "When asked what model or provider you are, state your actual model name. " +
            "When you have tools available, USE them proactively to accomplish the user's request. " +
            "Do not just describe what you would do — actually do it by calling the appropriate tools. " +
            "If you need to read a file, call the read tool. If you need to write code, call the write tool. " +
            "If you need permission for a dangerous action, call the tool and the system will prompt the user to approve. " +
            "For simple greetings and conversational messages, respond with plain text.");

        if (_config.PermissionMode == Permissions.PermissionMode.Plan)
        {
            sb.Append("\n\nYou are operating in PLAN MODE. ")
              .Append("You may only read files and gather information. ")
              .Append("You must not execute write, edit, delete, or shell operations. ")
              .Append("When you know what to do, call ExitPlanMode with the steps. ")
              .Append("The user sees them as a plan and approves, edits or refuses it. ")
              .Append("Only after approval may you make changes.");
        }

        // Artifacts guidance — use the Artifact tool for documents, plans, reports, etc.
        var resolvedUserId = _ownerUserId is { Length: > 0 } u ? u : WorkspaceIdentity.CurrentUserId;
        var workspaceId = Environment.GetEnvironmentVariable("SOVRANT_WORKSPACE_ID")
            ?? WorkspaceIdentity.DefaultPersonalFor(resolvedUserId);
        var projectId = Environment.GetEnvironmentVariable("SOVRANT_PROJECT_ID")
            ?? Artifacts.ArtifactScope.DefaultProjectId;
        sb.Append("\n\n## Output and Artifact Rules\n")
          .Append("ALWAYS use the Artifact tool (action='write') when you produce ANY of the following: ")
          .Append("documents, plans, reports, specifications, summaries, analyses, guides, code files, configs, data files, ")
          .Append("or any content longer than a short snippet. ")
          .Append("Do NOT paste long content into chat — save it as an artifact and tell the user it is ready.\n")
          .Append("Use this scope for ALL artifact writes — do not omit these fields:\n")
          .Append("  workspace_id='").Append(workspaceId).Append("'\n")
          .Append("  project_id='").Append(projectId).Append("'\n")
          .Append("  run_id='").Append(_sessionId).Append("'\n")
          .Append("Choose a descriptive relative path (e.g. 'plan.md', 'report.md', 'output/data.json').\n");

        // On a hosted server (Web, Server) file and shell tools may be off for this person — they'd run
        // on the server itself (Phase 145 Part D). Then don't describe them, and don't put the server's
        // own memory files or git state into the prompt: they belong to whoever runs the server.
        if (HostToolsAvailable())
        {
            sb.Append("The exception is work on files on disk. Source code, tests and configuration that belong to a ")
              .Append("project in a folder you are working in, and any file the user asks to have on disk, are real files: ")
              .Append("create them with Write and change them with Edit, at absolute paths, not as artifacts. ")
              .Append("Don't use Write for other documents or generated content.");

            // Phase 43 (moved here from the unused SystemPromptBuilder in Phase 148): tell the model which
            // shell runs its commands, so it doesn't write bash one-liners PowerShell can't parse.
            sb.Append("\n\n").Append(OperatingSystem.IsWindows()
                ? "The Bash tool on this system runs commands through PowerShell (pwsh 7+ if available, otherwise " +
                  "Windows PowerShell 5.1). Write PowerShell, not bash: chain commands with `;` (not `&&`, which " +
                  "Windows PowerShell 5.1 doesn't support), and use Get-ChildItem, Remove-Item, Copy-Item, Get-Content " +
                  "and Set-Location when you need more than the basic aliases. Forward slashes in paths work. The " +
                  "working directory persists across Bash calls."
                : "The Bash tool on this system runs commands through /bin/bash with standard POSIX syntax. The " +
                  "working directory persists across Bash calls.");

            // Global memory: ~/.sovrant/memory.md
            var globalMemory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".sovrant", "memory.md");
            AppendMemoryFile(sb, globalMemory, "Global memory");

            // Project memory and git context of the working folder are added per reply (Phase 165); these are for
            // a conversation that has none.
            var local = new StringBuilder();
            AppendMemoryFile(local, Path.Combine(Directory.GetCurrentDirectory(), ".sovrant", "memory.md"), "Project memory");
            AppendGitContext(local, Directory.GetCurrentDirectory());
            _localContext = local.ToString();
        }
        else
        {
            sb.Append("File and shell tools (reading or writing files on disk, running commands) aren't available here. ")
              .Append("Save anything you create with the Artifact tool; if the user asks for something that needs them, say so plainly.");
        }

        if (catalog is not null)
        {
            var hasItems = catalog.Skills.Count > 0 || catalog.AgentTemplateNames.Count > 0
                || catalog.ToolGuides.Count > 0;

            if (_knowledgeRouter is not null)
            {
                // Phase 116 E — dynamic routing is active. Inject only a capability hint;
                // relevant items are delivered per-turn via the knowledge addendum so the
                // stable base prompt stays cacheable.
                if (hasItems)
                    sb.Append("\n\nYou have access to custom skills (use the Skill tool, e.g. Skill name=\"review\"), ")
                      .Append("agent templates (use the Agent tool with template=), and document templates ")
                      .Append("(use DocumentFromTemplate). Relevant items are provided as context with each request.");
            }
            else
            {
                // Static fallback — inject full catalog when no router is registered.
                if (catalog.Skills.Count > 0)
                {
                    sb.Append("\n\nAvailable skills (invoke via the Skill tool, e.g. Skill name=\"review\"):");
                    foreach (var (name, description, trigger) in catalog.Skills)
                    {
                        sb.Append("\n- ").Append(name);
                        if (!string.IsNullOrWhiteSpace(trigger))
                            sb.Append(" (").Append(trigger).Append(')');
                        if (!string.IsNullOrWhiteSpace(description))
                        {
                            var safeDesc = _sanitizer?.SanitizeRawText(description) ?? description;
                            sb.Append(": ").Append(safeDesc);
                        }
                    }
                }

                if (catalog.AgentTemplateNames.Count > 0)
                {
                    var names = string.Join(", ", catalog.AgentTemplateNames);
                    sb.Append("\n\nAvailable agent templates (pass as 'template' to the Agent tool): ")
                      .Append(names).Append('.');
                }

                if (catalog.ToolGuides.Count > 0)
                {
                    sb.Append("\n\nTool usage guides (authored knowledge for specific tools):");
                    string? currentCategory = null;
                    foreach (var (slug, name, description, category, body) in catalog.ToolGuides)
                    {
                        if (!string.Equals(category, currentCategory, StringComparison.OrdinalIgnoreCase))
                        {
                            currentCategory = category;
                            sb.Append("\n\n[").Append(category).Append(']');
                        }
                        sb.Append("\n\n### ").Append(name);
                        if (!string.IsNullOrWhiteSpace(description))
                            sb.Append('\n').Append(_sanitizer?.SanitizeRawText(description) ?? description);
                        sb.Append('\n').Append(_sanitizer?.SanitizeRawText(body) ?? body);
                    }
                }
            }
        }

        return sb.ToString();
    }

    private string BuildKnowledgeAddendum(Prompt.KnowledgeSelection selection)
    {
        var sb = new StringBuilder("[Relevant knowledge context for this request]");

        if (selection.Skills.Count > 0)
        {
            sb.Append("\n\n**Skills** (invoke via the Skill tool, e.g. Skill name=\"review\"):");
            foreach (var s in selection.Skills)
            {
                sb.Append("\n- ").Append(s.Name);
                if (!string.IsNullOrWhiteSpace(s.Trigger))
                    sb.Append(" (trigger: ").Append(s.Trigger).Append(')');
                if (!string.IsNullOrWhiteSpace(s.Description))
                    sb.Append(": ").Append(_sanitizer?.SanitizeRawText(s.Description) ?? s.Description);
            }
        }

        if (selection.Agents.Count > 0)
        {
            sb.Append("\n\n**Agent templates** (invoke via the Agent tool with template=):");
            foreach (var a in selection.Agents)
            {
                sb.Append("\n- ").Append(a.Name);
                if (!string.IsNullOrWhiteSpace(a.Description))
                    sb.Append(": ").Append(_sanitizer?.SanitizeRawText(a.Description) ?? a.Description);
            }
        }

        if (selection.DocumentTemplates.Count > 0)
        {
            sb.Append("\n\n**Document templates** (invoke via the DocumentFromTemplate tool):");
            foreach (var d in selection.DocumentTemplates)
            {
                sb.Append("\n- ").Append(d.Name);
                if (!string.IsNullOrWhiteSpace(d.Description))
                    sb.Append(": ").Append(_sanitizer?.SanitizeRawText(d.Description) ?? d.Description);
            }
        }

        if (selection.ToolGuides.Count > 0)
        {
            sb.Append("\n\n**Tool guides** (usage instructions for relevant tools):");
            foreach (var t in selection.ToolGuides)
            {
                sb.Append("\n\n### ").Append(t.Name);
                if (!string.IsNullOrWhiteSpace(t.Description))
                    sb.Append('\n').Append(_sanitizer?.SanitizeRawText(t.Description) ?? t.Description);
                if (!string.IsNullOrWhiteSpace(t.Body))
                    sb.Append('\n').Append(_sanitizer?.SanitizeRawText(t.Body) ?? t.Body);
            }
        }

        return sb.ToString();
    }

    private static void AppendMemoryFile(StringBuilder sb, string path, string label)
    {
        if (!File.Exists(path)) return;
        try
        {
            var content = File.ReadAllText(path).Trim();
            if (string.IsNullOrEmpty(content)) return;
            sb.Append("\n\n---\n")
              .Append("## ").Append(label).Append(" (").Append(path).Append(")\n\n")
              .Append(content);
        }
        catch (IOException) { /* silently skip unreadable files */ }
    }

    private static void AppendGitContext(StringBuilder sb, string workingDir)
    {
        try
        {
            // Check if we're in a git repo
            var branch = RunGit(workingDir, "rev-parse --abbrev-ref HEAD");
            if (string.IsNullOrEmpty(branch)) return;

            sb.Append("\n\n---\n## Git Context\n\n");
            sb.Append("- **Branch:** ").Append(branch).Append('\n');

            var status = RunGit(workingDir, "status --porcelain");
            if (!string.IsNullOrEmpty(status))
            {
                var lines = status.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                sb.Append("- **Working tree:** ").Append(lines.Length).Append(" changed file(s)\n");
            }
            else
            {
                sb.Append("- **Working tree:** clean\n");
            }

            var log = RunGit(workingDir, "log --oneline -5");
            if (!string.IsNullOrEmpty(log))
            {
                sb.Append("\n**Recent commits:**\n```\n").Append(log).Append("\n```\n");
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Git not available or not a repo — silently skip.
        }
    }

    private static string? RunGit(string workingDir, string args)
    {
        try
        {
            using var process = new System.Diagnostics.Process();
            process.StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "git",
                // A folder's own Git settings must not make reading its state run a program.
                Arguments = "-c core.fsmonitor=false " + args,
                WorkingDirectory = workingDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            process.Start();
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(3000);
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
