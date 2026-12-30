namespace Sovrant.Api.Ui;

/// <summary>Which front end is showing Help. A how-to names that front end's own buttons.</summary>
public enum HelpSurface
{
    Web,
    Desktop,
}

/// <summary>The screen a how-to's button opens. Each front end maps these to its own pages.</summary>
public enum HelpTarget
{
    Chat,
    Home,
    Activity,
    Agents,
    Orchestration,
    Workflows,
    Skills,
    BuiltIn,
    Artifacts,
    Memory,
    Settings,
    Providers,
    Workspaces,
    PlatformIntegrations,
    Users,
    Governance,
    Diagnostics,
}

/// <summary>One "how do I…" answer: numbered steps, an optional tip and an optional button to the screen. <paramref name="Soon"/> marks something not built yet.</summary>
public sealed record HelpHowTo(string Title, IReadOnlyList<string> Steps, string? Tip = null, HelpTarget? Target = null, bool Soon = false)
{
    /// <summary>The button's text, such as "Open Skills".</summary>
    public string? TargetLabel => Target is { } t ? "Open " + HelpContent.NameOf(t) : null;

    /// <summary>The steps with their numbers ("1.", "2.", …), for a front end without an ordered list.</summary>
    public IReadOnlyList<HelpStep> NumberedSteps => Steps.Select((text, i) => new HelpStep($"{i + 1}.", text)).ToList();
}

public sealed record HelpStep(string Number, string Text);

public sealed record HelpTopic(string Id, string Group, string IconName, string Title, string Summary, string Lead, IReadOnlyList<HelpHowTo> HowTos, bool AdminOnly = false)
{
    public string CountText => HowTos.Count == 1 ? "1 how-to" : $"{HowTos.Count} how-tos";
}

/// <summary>A shortcut on the Help home, such as "Keep a chat private".</summary>
public sealed record HelpTask(string Label, string TopicId);

/// <summary>A search result: the how-to and the topic it belongs to.</summary>
public sealed record HelpHit(HelpTopic Topic, HelpHowTo HowTo);

/// <summary>
/// Phase 160 — everything Help says, for Web and Desktop (design: <c>docs/design/web.html</c>, "Help"). It describes what
/// the app does today: when a screen or a button changes, change its how-to here. Admin topics are never returned to members.
/// </summary>
public static class HelpContent
{
    private const string Basics = "Basics";
    private const string Automation = "Agents and automation";
    private const string Knowledge = "Knowledge";
    private const string AccountGroup = "Account and fixes";
    private const string Admins = "Running Sovrant (admins)";

    public static IReadOnlyList<HelpTask> Tasks { get; } =
    [
        new("Start a conversation", "start"), new("Keep a chat private", "chat"), new("Create a project", "projects"),
        new("Find an old chat", "activity"), new("Run an agent", "agents"), new("Automate a task", "workflows"),
        new("Make a document", "files"), new("Fix a model error", "trouble"),
    ];

    private static readonly IReadOnlyList<HelpTopic> s_web = Build(HelpSurface.Web);
    private static readonly IReadOnlyList<HelpTopic> s_desktop = Build(HelpSurface.Desktop);

    /// <summary>The topics this person may see, in reading order.</summary>
    public static IReadOnlyList<HelpTopic> Topics(HelpSurface surface, bool isAdmin)
    {
        var all = surface == HelpSurface.Web ? s_web : s_desktop;
        return isAdmin ? all : all.Where(t => !t.AdminOnly).ToList();
    }

    /// <summary>How-tos that contain every word of <paramref name="query"/> in their topic name, title, steps or tip.</summary>
    public static IReadOnlyList<HelpHit> Search(HelpSurface surface, bool isAdmin, string? query)
    {
        var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [];
        return (from topic in Topics(surface, isAdmin)
                from howTo in topic.HowTos
                let text = string.Join(' ', [topic.Title, howTo.Title, .. howTo.Steps, howTo.Tip ?? string.Empty])
                where words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))
                select new HelpHit(topic, howTo)).ToList();
    }

    public static string NameOf(HelpTarget target) => target switch
    {
        HelpTarget.BuiltIn => "Built into Sovrant",
        HelpTarget.PlatformIntegrations => "Platform Integrations",
        _ => target.ToString(),
    };

    private static HelpHowTo How(string title, string[] steps, string? tip = null, HelpTarget? go = null, bool soon = false) =>
        new(title, steps, tip, go, soon);

    private static IReadOnlyList<HelpTopic> Build(HelpSurface surface)
    {
        var web = surface == HelpSurface.Web;

        return
        [
            new("start", Basics, IconNames.Dashboard, "Getting started", "Your first five minutes: model, first chat, Home.",
                "Sovrant is your private AI workspace. You bring a model, chat with it, and let agents do longer work for you.",
                [
                    How("Choose a model", ["Open a chat.", "Click the model chip under the message box.", "Pick a model. The choice applies to you only."],
                        "No model listed? Your admin has not set up a provider for this workspace yet.", HelpTarget.Chat),
                    How("Start your first conversation", ["Click New chat in the left rail, or press Ctrl N.", "Type what you need, or pick a suggestion.", "Press Send. Press Stop to interrupt a reply."],
                        go: HelpTarget.Chat),
                    How("See what has been happening", ["Open Home. Overview shows your next steps.", "Switch to Activity for every chat and run."],
                        go: HelpTarget.Home),
                ]),
            new("chat", Basics, IconNames.Chat, "Chatting", "Send, stop, remember, keep private or share.",
                "Every conversation is saved. You decide whether only you can see it.",
                [
                    How("Answer when Sovrant asks to run a command", ["Read the command on the card.", "Choose Allow once, Allow for this chat, Allow for 1 hour, or Decline.", "To undo one, open your Settings and find Remembered approvals."],
                        "An approval covers that exact command. Installs, network, deploy and delete commands ask every time."),
                    How("Keep a conversation private or share it", ["Open the conversation.", "Click Private or Shared at the top of the chat."],
                        "Shared means people in your workspace, and admins, can see it."),
                    How("Save something for every future chat", ["Click Remember in the chat.", "Write the note, and tick Private if it is only for you.", "Save. The note is added to Memory."],
                        go: HelpTarget.Memory),
                    How("Use your connected tools", ["Click + under the message box, then Tools & integrations.", "Turn on what this chat may use."],
                        "Your admin connects the integrations."),
                    How("Try a reply again, or change what you asked", ["Click Regenerate under the reply, or Edit under your message.", "Move between versions with the arrows."],
                        "Nothing is overwritten. Commands and files from an earlier version are not undone."),
                    How("See numbers as a chart", ["Ask for a comparison or a trend, with the numbers or where to find them.", "Point at the chart to read its values, or click Show table."], "Copy data puts the numbers on the clipboard for a spreadsheet. Turn charts off in Settings, Chat defaults.", HelpTarget.Settings),
                    How("Answer a form in a reply", ["Fill in the fields and click Send answers, or click Answer in words instead.", "To correct an answer, click Change and send again."],
                        "Sending a form runs nothing by itself. Never type passwords or keys into a chat.", HelpTarget.Settings),
                    How("Ask a suggested question", ["Click a button under the latest reply. It goes into the message box.", "Change it if you like, then send."],
                        "Suggestions follow the Charts and forms in replies setting.", HelpTarget.Settings),
                    How("Save a conversation as a file", ["Click Export under a reply.", web ? "Choose Markdown or JSON, then Download." : "Choose Markdown or JSON, then Save as…."],
                        "The file is not protected by Sovrant."),
                    How("Attach files", ["Click + under the message box and choose Attach files, or drop files on the chat.", "Wait for ready, then send your message.", "Click Download on a sent file to get it back."],
                        "Up to 10 files a message, 25 MB each. They stay with the chat and go when you delete it. The agent reads text, code, PDF, Word, PowerPoint and Excel files."),
                    How("Pick an agent, skill or document", ["These will be in the + menu under the message box."], soon: true),
                ]),
            new("projects", Basics, IconNames.Projects, "Projects and folders", "Group conversations and files by piece of work.",
                "A project holds one piece of work: its conversations, files, documents and memory.",
                [
                    How("Create a project", ["Click New beside Projects in the left rail.", "Name it and choose Team or Private.", "Create. You are its Lead."],
                        "Private: only people you add, plus workspace admins."),
                    How("Look at a project's files", ["Open the project and click Files.", "Click a folder to open it, or a file to read it.", "Click Download, or Download folder (.zip)."],
                        "Read only. Hidden files and system folders are not shown. Changes to code go through chat and source control."),
                    How("File a conversation", ["Open the conversation menu and choose Move…, or drag it onto a project or folder.", "If more people would be able to read it, Sovrant asks first."]),
                    How("Use folders", ["Open a conversation menu, choose Move…, pick the project, then New folder.", "Drag other conversations onto the folder. For a folder inside it, open its menu and choose New subfolder."],
                        "Folders are yours alone. They are Sovrant's own way of filing, not folders on a computer."),
                    How("Choose which folders on disk Sovrant may use", ["For a project, open it, then Settings, and find Folders on disk. Only its Lead can change them.", "For chats outside a project, open your Settings and find Folders Sovrant may use.", "For one chat, click Folders at the top of the chat."],
                        web ? "These folders are on the Sovrant server. When a tool needs another folder, the chat asks you." : "These folders are on this computer. When a tool needs another folder, the chat asks you."),
                    How("Choose where new files are saved", ["Add the folder to the project's or your own list.", "Click Save here beside it."],
                        "With no folder set in a new project, Sovrant asks where to save the first new file. System folders are always refused."),
                ]),
            new("activity", Basics, IconNames.Search, "Finding your work", "Search and filter every chat and run.",
                "Activity lists chats, agent runs, team runs, swarm runs and workflow runs in one place.",
                [
                    How("Find a conversation or run", ["Open Home, then Activity.", "Search by title or agent name.", "Narrow by kind, status, project or date."],
                        "Search looks at titles and agent names, not message text.", HelpTarget.Activity),
                    How("See what teammates have shared", ["In Activity, change Mine to Everyone's public.", "Use Person to see one teammate."],
                        go: HelpTarget.Activity),
                    How("Delete a conversation", ["In Activity, open the menu on your row and choose Delete.", "Confirm. It cannot be undone."]),
                ]),
            new("agents", Automation, IconNames.Agents, "Agents", "Assistants with their own instructions and tools.",
                "An agent is a ready-made assistant for one kind of job, such as reviewing or planning.",
                [
                    How("Chat with an agent", ["Switch the left rail to Agents, then open Agents.", web ? "Click an agent, then Chat as." : "Click an agent, then Launch chat."],
                        go: HelpTarget.Agents),
                    How("Give an agent one job", ["Open the agent.", "Describe the task, then Run now.", "The result is kept with the agent's runs and in Activity."],
                        "Admins create and edit agents.", HelpTarget.Agents),
                ]),
            new("teams", Automation, IconNames.Swarm, "Teams and swarms", "Put several agents on one task.",
                "A team runs agents in a set way. A swarm splits a task and works on the parts together.",
                [
                    How("Create and run a team", ["Open Orchestration and click New team.", "Add members and choose how they run.", "Describe the task, then run the team."],
                        go: HelpTarget.Orchestration),
                    How("Change swarm defaults", [web ? "Open Orchestration, then Defaults." : "Open Orchestration, then Swarm defaults.", "Change the settings and save."],
                        go: HelpTarget.Orchestration),
                ]),
            new("workflows", Automation, IconNames.Workflow, "Workflows", "Plan longer work, check the plan, let it run.",
                "A workflow turns a goal into steps and works through them.",
                [
                    How("Create a workflow", ["Open Workflows and click New workflow.", "Describe the goal, and add your own steps if you like.", "Create. Sovrant plans it and runs it in the background."],
                        go: HelpTarget.Workflows),
                    How("See a workflow's steps as a diagram", ["Open the workflow.", "On Plan, click Diagram. Each step shows how far it has come."],
                        go: HelpTarget.Workflows),
                    How("Answer a workflow that needs review", ["Open the workflow marked Needs review.", "Read the plan or result.", "Edit and save the steps, or Resume to carry on."],
                        go: HelpTarget.Workflows),
                ]),
            new("knowledge", Knowledge, IconNames.Knowledge, "Skills and tools", "Ready-made ways of working, and what agents can use.",
                "Skills are saved instructions you can reuse. Tools are the actions Sovrant can take.",
                [
                    How("Use a skill that comes with Sovrant", ["Open Help, then Built into Sovrant.", "On Skills, click Use in chat."], go: HelpTarget.BuiltIn),
                    How("Use one of your team's skills", ["Open Knowledge, then Skills.", "Pick a skill and click Use in chat."], go: HelpTarget.Skills),
                    How("See what a tool does", ["Open Help, then Built into Sovrant.", "On Tools, click Read."], go: HelpTarget.BuiltIn),
                ]),
            new("files", Knowledge, IconNames.File, "Documents, code templates and artifacts", "Make documents and get your files back.",
                "Templates give Sovrant a shape to follow. Artifacts are the files that agents make.",
                [
                    How("Create a document", ["Ask for it in chat, or open Help, then Built into Sovrant.", "On Document templates, click Use in chat."], go: HelpTarget.BuiltIn),
                    How("Read a code template", ["Open Help, then Built into Sovrant.", "On Code templates, click Read."], go: HelpTarget.BuiltIn),
                    How("Get back what was made", ["Open Artifacts.", web ? "Open a file to preview it, then download it." : "Open a file to preview it, or use Download .zip or Open folder."],
                        go: HelpTarget.Artifacts),
                ]),
            new("memory", Knowledge, IconNames.Rename, "Memory", "What Sovrant remembers between chats.",
                "Memory holds your notes, plus patterns and summaries learned from past work. Notes are added to every chat.",
                [
                    How("Add or remove a note", ["Open Knowledge, then Memory.", "Write the note and save. Tick Private to keep it to yourself.", "Delete notes that are out of date."],
                        go: HelpTarget.Memory),
                ]),
            new("account", AccountGroup, IconNames.Private, "Your account and shortcuts", "Your name, password, chat defaults, theme and keys.",
                "Open Settings from your name at the bottom of the left rail.",
                [
                    How("Change your display name", ["Open Settings, then Profile.", "Type the name teammates should see. Leave it empty to use your email's."], go: HelpTarget.Settings),
                    How("Change your password", ["Open Settings, then Security.", "Choose Change password, and type your current one and the new one.", "Sign in again with the new password: every other sign-in ends too."], go: HelpTarget.Settings),
                    How("Set the model and limits for new chats", ["Open Settings, then Chat defaults.", "Pick the model, the longest answer (max tokens) and the web search."], "Check what you ask for makes Sovrant ask what you mean when a message is unclear. A workspace admin's max tokens or web search wins in that workspace's chats.", HelpTarget.Settings),
                    How("Change the theme or permission mode", ["Open Settings.", "Choose a theme, or how Sovrant asks before using tools."], go: HelpTarget.Settings),
                    How("Sign out", web
                            ? ["Click your name at the bottom of the left rail.", "Sign out, or sign out of all browsers."]
                            : ["Click the Sign out button next to your name, at the bottom of the left rail."]),
                    How("Keyboard shortcuts", web
                            ? ["Ctrl K opens the command palette.", "Ctrl N starts a conversation; / jumps to search.", "G then H goes Home; G then A switches Chat and Agents.", "Press ? to see them all."]
                            : ["Ctrl K opens the command palette.", "Ctrl N starts a conversation."]),
                ]),
            new("trouble", AccountGroup, IconNames.Warning, "Troubleshooting", "The problems people hit most.",
                "Try these first. If it still fails, send your admin the exact message you see.",
                [
                    How("The model does not answer, or reports a key error", ["Pick another model from the chip under the message box.", "Ask your admin to check the provider key in Providers."]),
                    How("An integration says Unavailable", ["Read the sentence on the card; it says why.", "Click Retry, or ask your admin to reconnect it."]),
                    How(web ? "I was signed out" : "I was logged out", web
                            ? ["Sign in again. Sessions end after a time without activity, or when an admin signs you out."]
                            : ["Sign in again. If it keeps happening, ask your admin to check your account."]),
                    How("I cannot find a conversation", ["Open Activity and clear the filters.", "Check you are in the right workspace (top left)."], go: HelpTarget.Activity),
                ]),
            new("providers", Admins, IconNames.Model, "Models and workspaces", "Connect providers and decide who gets what.",
                "Members can only use the models you set up.",
                [
                    How("Add a model provider", ["Open Admin, then Providers.", "Click Add provider and enter the key.", "Choose which workspaces can use it."], go: HelpTarget.Providers),
                    How("Set up a workspace", ["Open Admin, then Workspaces.", "Choose its providers, integrations and members."], go: HelpTarget.Workspaces),
                    How("Connect an integration", ["Open Admin, then Platform Integrations.", "Add an MCP server and connect it."], go: HelpTarget.PlatformIntegrations),
                ], AdminOnly: true),
            new("people", Admins, IconNames.Admin, "People and safety", "Accounts, rules and checks.",
                "Who can sign in, what agents may do, and how to check the system is healthy.",
                [
                    How("Approve or remove people", ["Open Admin, then Users.", "Approve, disable or sign someone out."], go: HelpTarget.Users),
                    How("Set what agents may do", ["Open Governance for permissions, blocked commands and protected files.", "Open Trust Boundary to clean prompts before they leave."], go: HelpTarget.Governance),
                    How("Stop or approve a command", ["Open Governance and find Command rules.", "Enter the program, for example npm, and a subcommand such as publish.", "Choose Deny or Ask each time, then Add rule.", "Check it with Test a command. Nothing is run."], go: HelpTarget.Governance),
                    How("Always allow a command", ["Open Governance and find Always-allowed commands.", "Enter how it starts, for example npm test, then Add.", "Or choose Always allow on the card when Sovrant asks."], tip: "It applies to everyone. A command rule still wins. Installs, network, deploy and delete commands always ask.", go: HelpTarget.Governance),
                    How("Limit where Sovrant may go on disk", ["Open Governance and find the folder limit.", "Add the allowed locations. Everything else is then refused.", "Add blocked locations for exceptions inside them.", "Check it with Try a path."], tip: "These rules are guardrails, not an operating-system sandbox: a program Sovrant starts can still do what its account can. On Desktop the limit is meant for managed computers and starts switched off.", go: HelpTarget.Governance),
                    How("Check health and activity", ["Diagnostics shows provider and system health.", "Command Center shows what is running now."], go: HelpTarget.Diagnostics),
                ], AdminOnly: true),
        ];
    }
}
