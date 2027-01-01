# Changelog

All notable changes to Sovrant are documented here.

Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Versions correspond to tags on the `main` branch.

---

## [Unreleased]

### Added

- **Answer what an agent asks, from your own program.** Send `"ask": true` with a streamed `POST /v1/chat/completions` and Server sends approvals, folders, plans and the agent's questions, answered on `POST /v1/sessions/{id}/asks/{askId}`. AG-UI now carries the questions too. The SDK has `ask`, `onAsk` and `answerAsk`.
- **Agents through a Server.** The Agents page now works in Web and Desktop connected to a Server: list, create, edit, delete and run agents, with approval cards during a run. Server has `/v1/agents` and `POST /v1/agents/{name}/runs`, and the SDK `listAgents`, `createAgent`, `updateAgent`, `deleteAgent` and `runAgent`.
- **Workflows through a Server.** The Workflows page now works in Web and Desktop connected to a Server: create, plan, review, run, cancel and export. Server has `GET /v1/workflows/{id}/progress` and `POST /v1/workflows/{id}/run?wait=false`, and the SDK `getWorkflowProgress` and `startWorkflow`. Creating a workflow now checks that the caller can use the project or workspace.
- **Library and Skills through a Server.** Both pages, and a chat's skills, now work in Web and Desktop connected to a Server. Server has `GET /v1/library/viewer`, and the SDK has calls for the Library, team skills and a chat's skills.
- **Memory through a Server.** The Memory page and a project's memory now work in Web and Desktop connected to a Server. Server has `/v1/users/me/memory` and `POST` and `DELETE /v1/projects/{id}/memory`, and the SDK `listMyMemory`, `addMyNote`, `deleteMyMemory`, `addProjectMemory` and `deleteProjectMemory`.
- **Orchestration through a Server.** The Orchestration page now works in Web and Desktop connected to a Server: teams, members, run profiles, team runs and swarm defaults. Server has `GET` and `PUT /v1/swarm/config` and `DELETE /v1/teams/{id}/members/{memberId}`, and the SDK `getSwarmConfig`, `updateSwarmConfig` and `removeTeamMember`. Creating or running a team now checks that the caller can use the project.

### Fixed

- The SDK's `createTeam`, `addTeamMember` and `runTeam` now send the field names Server reads, so the workspace, project, system prompt and run options are no longer dropped.
- The Swarm defaults panel showed its Save button twice in Web, and named the wrong place it saves to in Desktop.

---

## [3.0.0] — 2026-12-30

Since 2.1.0: a much improved interface, with built-in **Help**; **voice input**; your own **Library** and team **Skills**; charts, tables, forms, diagrams and plan cards in chat; projects and folders you choose on disk, with approvals you can remember; a choice of agent engine; the command line set up and working end to end; and Sovrant on **.NET 11**.

### Upgrading from 2.1.0

This is a major version because some setups need a change. Back up `~/.sovrant` and your database first.

- **.NET 11.0.1 or later is required** (SDK 11.0.101 to build). .NET 10 is no longer enough.
- **Automatic model switching is gone,** and no model is picked for you. Remove `SOVRANT_INTENT_ROUTING`, `SOVRANT_FREE_MODELS_ONLY`, `SOVRANT_ROUTING_*` and `SOVRANT_TIER_MODELS`, and choose a provider and model.
- **Server picks no model for anyone.** Each person, admins included, picks one before chats, webhooks or runs are answered. Scripts that relied on the configured model should call `PUT /v1/users/me/model` first.
- **Server listens on this machine only.** Set `SOVRANT_BIND` if other machines or a container's port connect to it.
- **Web connected to a Server no longer reads `SOVRANT_API_TOKEN`;** each person signs in.
- **Back up `~/.sovrant/credentials/.keystore`** along with the database, and copy it to every server that shares one.
- **Commands that tools run no longer get Sovrant's own keys** (provider and search keys, `SOVRANT_*` secrets) from the environment. Pass any a script needs explicitly.
- **Approvals are asked more often,** and dangerous commands are blocked at the default governance level.
- **On Web and Server only admins control folders.** Folder lists and folder approvals people had set stop applying.
- **Send `"stream": true`** to `/v1/chat/completions` if you expect a stream.
- **Tick your integrations again** in chats that relied on getting every server's tools.
- **Code and document templates you edited or added become Library pages** and are no longer used as templates.
- **Skills are added through `/v1/team-skills`.** `POST /v1/knowledge/skills/{slug}` no longer adds them.
- **The database upgrades itself** on SQLite (V050 to V060). An existing Postgres database needs the updated schema applied (with the Supabase CLI, `supabase db push`); some new features are SQLite only.

### Added

- **Release downloads.** One zip each for Web, Desktop, Server and the command line, built by a Release workflow. Each runs on Windows, Linux and macOS with .NET 11 installed. A published Web app can now be started from any folder, and [AGENTS.md](AGENTS.md) records how releases are made.
- **Docker for Web.** `docker compose up -d --build` runs Sovrant Web with its SQLite database, encryption key and files in one volume; a `.env` file is optional. See [docs/docker.md](docs/docker.md).
- **Artifacts and Users on connected Desktop.** Connected to a Server, Desktop lists what the Server saved, and previews, opens and downloads it. Admins also get the Users page: accounts, registration, approval and password reset.
- **Speak a message.** A microphone beside Send, in Web and Desktop. Speech is written out on the computer running Sovrant with Whisper, lands in the message box for you to check, and is never sent by itself. An admin sets it up once under **Governance → Voice input**, which downloads the speech model (142 MB).
- **Your team's own skills.** **Knowledge → Skills**, in Web and Desktop: write one, paste a `SKILL.md`, upload a folder or `.zip`, or import from a public Git repository (the open Agent Skills format). Choose who can use it, then add it to a chat with **+ Skill** or its `/command`. Imports and uploads are checked and nothing is run; a skill's scripts stay off until an admin allows them (on Web and Server, a server admin), and each run still asks. A change to the skill's files turns them off again. An admin can connect a ClamAV scanner with `SOVRANT_CLAMD`. Server has `/v1/team-skills` and `/v1/sessions/{id}/skills`. Skills written earlier become team skills.
- **Windows and macOS are checked.** Every pull request is now built and tested on Linux, Windows and macOS.
- Web connected to a Server now shows Artifacts, and admins can manage code folders there (Governance), with matching server endpoints and SDK calls.
- **Command line providers and models.** `/model` and `/provider` in chat switch and remember the choice, and `sovrant provider list|add|use|remove` manages providers, in scripts too.
- **Governance through a Server.** Admins manage the whole Governance page from Web or Desktop connected to a Server, including command rules, code folders and who works in them. Server has `/v1/governance`, `/test-command` and `/test-path`, with matching SDK calls.
- **Your model and Settings through a Server.** Connected to a Server, Web and Desktop have the model picker again, and your name and chat defaults are kept on the Server. Server has `/v1/users/me/models`, `/v1/users/me/model` and `/v1/users/me/preferences`, with matching SDK calls.
- **Command line checks and sign-in.** `sovrant doctor` says what works and what to do about what doesn't. With several accounts on a computer the chat asks you to sign in, and it opens by saying which account, provider and model it uses.
- **Providers and workspaces through a Server.** Admins manage providers, and which providers each workspace may use, from Web or Desktop connected to a Server. Server keeps the keys and never returns them, and has `/v1/providers` and matching SDK calls. Changing a provider's address to another host asks for its key again. A workspace's general settings and integrations are not managed while connected.
- **Command line setup.** `sovrant init` asks for your account, provider, key and model, and saves them where Desktop and Web read them. A bare `sovrant` on a new computer starts it.
- **Attach files to a chat.** **+ → Attach files** or drop them on the chat, in Web and Desktop, connected or not. Up to 10 a message, 25 MB each. Server has `/v1/sessions/{id}/files`, a `files` field on its chat routes, and the JavaScript SDK has calls for them.
- **A project's files.** A new **Files** tab on the project page, in Web and Desktop, shows the project's code folders, read only: look at a file, download it, or download a folder as a .zip. Server has `/v1/projects/{id}/files`, and the JavaScript SDK has calls for it.
- **Library.** A new page under **Knowledge** (Web and Desktop) for what your agents can read: upload PDF, Word, PowerPoint, Excel, text and Markdown files, or write a page. Each item is for just you, one project or the whole workspace, and is used when relevant, always (short pages) or not at all. Every chat and run can search it and names its sources. **Add to Library** on an artifact or a chat's file card keeps a copy there. A server offers the same under `/v1/library`.
- **Built into Sovrant.** A read-only page in **Help** (Web and Desktop) lists the skills, tools, code templates and document templates Sovrant ships, with **Read** and **Use in chat**.
- **Artifacts has its own menu item**, and on Web it also lists the artifacts of the projects you can open.
- **Tools load when a chat needs them.** A chat now starts with the basic tools (files, commands, web search, artifacts). Documents, code building, code navigation, agents and teams, and extras load when the work needs them and stay for that chat. The composer's **Tools** menu sets each group to Auto, On or Off for one chat, and **+ → Tools & integrations** opens it on Web and Desktop. When a group that is off is needed, the reply offers to turn it on. Agents with their own tool list are unchanged.
- **Prompt caching for Claude and Qwen.** Requests that carry tools now ask OpenRouter (and Anthropic, when connected directly) to cache what repeats, so tool rounds cost less. Writing the cache costs a quarter more than plain input, reading it about a tenth. The **Usage** tab shows how many tokens were read from the cache.
- **Usage charts.** A **Usage** tab on **Home** (your own chats and runs) and, for admins, on **Command Center** (everyone, totals only): estimated cost, tokens, runs and how many succeeded, typical run time, and a table by model, over 7, 30 or 90 days, in Web and Desktop. Each chat turn's usage is now saved with its person, so tokens and cost count from this version on.
- **Views from integrations (Web and Desktop, Phase 102, MCP Apps).** An integration can show its own screen in a chat. Sovrant asks first (**Show once**, **Always for that integration** or **Text only**), and the text answer is always there. The view runs in a closed box that can't see the chat, files or sign-in and, unless the integration declares addresses, can't reach the network. **Governance > Integrations in chat** is *Off*, *Ask first* (default) or *Always show*. When a view asks to do something, Sovrant's own approval card appears outside the frame every time, whatever the permission mode, and only that integration's tools can be asked for. Views are not shown again when a chat is reopened, and the model isn't told what was done from a view. On Desktop the view runs in an embedded web view (`Avalonia.Controls.WebView`) with an empty profile; on Linux it needs WPE WebKit or WebKitGTK, and without one the card says so.
- **Other apps can chat with Sovrant Server (AG-UI, Phase 163).** Apps built on the open AG-UI standard can use `POST /v1/ag-ui`. Off until an admin turns on **Governance > Other apps**. Each person signs in with their own token, the same rules apply, and anything that would change something is asked first. See `docs/frontend-integration.md`.
- **Tables in replies (Web and Desktop, Phase 150).** A reply can show a table as a card, with headline figures on top and **Copy data** to paste it into a spreadsheet. Numbers line up on the right. The same **Charts and forms in replies** setting turns it off.
- **Follow-up buttons (Web and Desktop, Phase 150).** The latest reply can offer up to three things to ask next. Clicking one puts it in the message box, so nothing is sent until you send it. They are left out of copied and exported replies, and the **Charts and forms in replies** setting turns them off.
- **Forms in replies (Web and Desktop, Phase 150).** When a reply needs several details, it can show a short form: text, email, number, date, list and tick box fields. The answers go back as an ordinary message, so a form runs nothing and skips no approval. **Answer in words instead** is always there, a half-filled form is kept while you visit other pages, and a sent form becomes a summary with **Change**, which makes a new version. Forms that ask for passwords or keys are not shown. The same **Charts and forms in replies** setting turns them off.
- **Charts in replies (Web and Desktop, Phase 150).** When numbers are easier to compare as a picture, a reply can show them as a card: headline figures on top, then a column or line chart with a legend and values on hover, **Show table** and **Copy data**. More than three series, too many points or numbers that don't line up are shown as a table that says why. **Settings > Chat defaults > Charts and forms in replies** turns it off per person. Charts are read with OpenUI.Lang.Core and drawn with OxyPlot (both MIT). Desktop connected to a server and the command line don't ask for charts or forms yet.
- **Regenerate, edit and export (Web and Desktop, Phase 152).** Under a reply, **Regenerate** offers **Try again** or **Try with another model**; under your own message, **Edit** reopens it in place. Nothing is overwritten: each makes a **version**, `‹ 2 of 2 ›` moves between them, and the model sees only the one on screen. Commands and files are not undone, and both say so when a reply changed something. **Export** saves the version on screen as Markdown or JSON, with passwords and keys Sovrant recognises removed and a warning that the file is no longer protected. Server: `GET` and `POST /v1/sessions/{id}/versions`, and `GET /v1/sessions/{id}?work=true`. **V054** adds `session_entries.parent_uid` and `sessions.head_uid` (additive; an existing Postgres database needs the updated schema applied, or versions are unavailable).
- **Choose the agent engine (Web and Desktop, Phase 164).** In **Governance > Agent engine** an admin can run new chats on Microsoft Agent Framework instead of Sovrant's own engine, which stays the default. Models, tools, approvals and folder rules are the same with either. A chat keeps the engine it started with, and the line under a reply names the engine when it isn't Sovrant's. If it can't start, the message isn't sent and the chat offers **Use Sovrant's engine** or **Try again**. Teams, swarms and workflows stay on Sovrant's engine. The Server API returns `engine` with a conversation, and `PATCH /v1/sessions/{id}` accepts `{"engine":"sovrant"}`. The `Microsoft.Extensions` packages move to 11.0.1.
- **Diagrams in replies and on Workflows (Web and Desktop, Phase 152).** When a model answers with a Mermaid diagram, both apps draw it in the colours of your theme, with **Show source**, **Copy**, **Download** (Desktop: **Save image…**) and **Open large**, and a description for screen readers. If it has a mistake, the source is shown with the reason and **Ask for a fix**. A workflow's plan can be shown as a **List** or a **Diagram**, with how far each step has come. Drawings are made without a browser or scripts, and links and colours in the source are left out. New dependencies: Mermaider and, on Desktop, Svg.Controls.Skia.Avalonia (both MIT).
- **Plans are cards you approve (Web and Desktop, Phase 152).** When Sovrant plans first, the steps show as a card with **Approve and run**, **Edit steps** and **Don't run**, also when connected to a server; the CLI asks too. While it works, one card shows each step as waiting, running, done or failed. Approving covers the plan only: commands and new folders still ask.
- **Replies are formatted while they arrive, and code is coloured (Web and Desktop, Phase 152).** Headings, lists, tables and code take shape as the words come in, without raw `**` or `#` marks. A code block says *Writing…* until it is complete, then offers *Copy*. Both apps read replies and colour code with the same new library, `Sovrant.Rendering`, so they look alike. If a reply is cut off, what arrived stays and a card offers **Try again**. New dependency: TextMateSharp (MIT).
- **Settings: everything of yours on one page (Web and Desktop, Phase 158).** **Profile** has a display name, shown on the rail, your messages, Home and to teammates (with your email beside it). **Security** has **Change password**, which ends every sign-in. **Chat defaults** has your model, max tokens, web search and **Check what you ask for** (Sovrant asks what you mean when a message is unclear), used by your own chats only; a value an admin set for the whole install, or for the chat's workspace, wins. **Profile** also lists your role in each workspace. **Appearance** has System, Light and Dark and **Reduce motion**. **About** shows the version and where the data is kept. Every control saves as it changes.
- **Approvals you can remember (Web and Desktop, Phase 161, part C).** The card for a shell command offers **Allow once**, **Allow for this chat** and **Allow for 1 hour** (in all your chats), and admins get **Always allow commands starting with …**. The first two cover exactly that command. Settings has **Remembered approvals** to see and revoke them, folders allowed for a chat included, and Governance has **Always-allowed commands**. Command rules always win. Chained or dynamic shell, package installs and publishes, network commands, deploys and destructive commands are asked about every time.
- **Choose which folders on disk Sovrant may use (Web and Desktop, Phase 161, part A).** A project has **Folders on disk** in its Settings (its Lead edits them) and each person has **Folders Sovrant may use** in theirs, for chats outside a project. When a tool needs another folder the chat asks: **Allow for this chat**, **Allow for this project** (or **Add to my folders**), or **Decline**. One folder is marked **Save here** and gets new files; with no folder set, the chat asks where to save the first one. System folders and places outside the admin limit are refused everywhere, with a folder in Documents offered instead. The chat header has a **Folders** chip that counts and lists the folders for that chat. Checked for the file and search tools and, best effort, for paths in shell commands. V052 adds `remembered_approvals` (additive).
- **A folder limit in Governance (Web and Desktop, Phase 161, part A).** An admin can set the places on disk Sovrant's file and shell tools may use, and places they may never use, and check them with **Try a path**. Nothing is limited until someone sets it. On Desktop it is an option for managed computers and comes last on the page.
- **Command rules in Governance (Web and Desktop, Phase 161, part B).** The built-in rules against dangerous commands are listed with a switch each. Admins can add their own: a program, an optional subcommand and flags, **Deny** or **Ask each time**, and a message the agent is given. "Ask each time" needs a person's approval for every matching command, even in a mode that skips approvals or after "allow for this turn"; where nobody can answer (the Server API, CI), the command does not run. A deny rule wins over an ask rule. **Test a command** says what would happen without running anything. Rules apply at Standard and Strict. Nothing changes until an admin changes a rule. Stored as `governance.command_rules` and `governance.disabled_command_rules`; no migration.
- **Help (Web and Desktop, Phase 160).** A **Help** item right below Knowledge, also in the collapsed rail: search, common "I want to…" tasks, short how-tos by topic with a button to the screen each one describes, and **Read everything** to see it all on one page. Members don't see the admin topics. Both apps share one set of text (`HelpContent`), which names each app's own buttons; a change to a screen should update its how-to.
- **Folders and approvals work while connected to a server (Web and Desktop, Phase 161).** The folder lists, the **Folders** chip, *Where to save* and the command and folder cards now use the connected Sovrant Server. The server asks over the chat connection and waits for the person's answer; turns nobody can answer are still refused. New endpoints: folders on disk, remembered approvals, and renaming a conversation (`PATCH /v1/sessions/{id}`). `GET /v1/sessions` also takes `?mine=true` and returns `owner_user_id`. See [docs/server.md](docs/server.md).
- **Deleting a conversation asks first (Phase 154, Web and Desktop).** The rail's *Delete conversation*, the Activity row menu's *Delete* and the rail's bulk *Delete* used to remove the conversation at once. Each now opens one confirmation ("Delete “Title”? This conversation and its messages will be deleted. It can't be undone."; the bulk one names the count). On Desktop Cancel is the default button, so Enter never deletes. Web reuses its existing delete dialog; Desktop gained a confirm dialog in the shared overlay. The Activity row menu on Web now closes when you pick an item.
- **Web files runs in the current folder (Phase 154).** Desktop already filed a team run, swarm run, agent run or workflow started from a library page in the project *and folder* you were in; Web only used the project. Web now remembers the folder you last clicked in the rail (a folder, or a conversation inside one) and passes it to Agents, Orchestration and Workflows. Changing project, scope or workspace clears it.
- **Home > Activity is the one session list (Phase 154, Web and Desktop).** Every chat, agent run, team run, swarm run and workflow run you have is in one list, with search, kind chips with counts, status, project and date filters and a paged table, one line per row with a small kind icon. Sessions in the rail show their kind icon, runs add a status dot, and the project page's **Conversations** tab is now **Sessions**. A **Show** filter switches between **Mine** and **Everyone's public** (your teammates' public sessions in workspaces you belong to, with an Owner column; private sessions never appear, and the rule is the one Activity always used). Your own rows have a ⋯ menu: Open, Move (Desktop), Make public or private (chats) and Delete. The stat tiles left Activity (the kind chips carry the same counts; Overview keeps its at-a-glance pills) and so did the Cost column and the per-row privacy toggle on runs and workflows (a run's privacy is set on the run itself). The rail link reads **All activity →**. New store scope `SessionHistoryFilter.Shared` (`SessionSharedScope`), applied in SQL and in the in-memory twin. Desktop's kind icons and labels moved into a shared `SessionKindDisplay` (as on Web), with parity tests. No migration. The admin Command Center keeps its own screen; moving it onto the same grid is the new Phase 155.
- **Edit a configured provider (Web and Desktop).** Admins could add and remove providers but not change one. Clicking a provider card now opens a drawer with *Name*, *Address* (for a proxy or self-hosted endpoint) and *Available in* per workspace, with **Save**, **Cancel**, **Test** and **Delete**. The API key is never shown; *Replace key* reveals an empty field that is stored only on Save, and a blank key keeps the current one. *Test* asks the provider's `/models` endpoint and says whether it answered, without echoing the key. The provider's id and credential never change, so chats and workspace settings keep working; if it is the active provider the running connection follows the new address and key. The standard drawer is now 720px wide (was 560px) and drawer footers have more room between buttons. No data changes.
- **Desktop: shared gallery pieces, with Skills and Tools converted (Phase 153).** A new `GalleryView` control (header with a count line, search, category chips with counts, a responsive card grid, a pager with *Per page*, and a side drawer that opens over the right edge) plus `SideDrawer`, `GalleryPager`, `AutoGridPanel` and a shared set of chip, card and button styles. Skills, Tools, Code Templates, Documents, Artifacts, Memory, Agents, Orchestration and Workflows now use it instead of the list-and-empty-detail split; Admin Users becomes a searchable table with status chips and a row drawer, Providers becomes cards with Add provider in the drawer, and Workspaces becomes cards whose drawer (General, Members, Providers, MCP servers) saves every change immediately (Memory pages and searches in the store, like Web): cards open in the drawer, Skills edit in the drawer, and Skills gain All / Built-in / Yours chips. No data changes.
- **Web: System Integrations shows the two database backends side by side (Phase 153).** Layout only; the test, initialise, migrate and switch actions are unchanged.
- **Web: Admin pages modernised (Phase 153).** Providers are cards with an *Add provider* panel; Users is a table with status chips, search, paging and a row menu (Approve and Reactivate stay one click); Governance, Trust Boundary and Diagnostics are two-column card grids, with a pass/fail summary on Diagnostics (every setting saves immediately; there is no save bar) on Diagnostics. Workspaces shows team workspaces as cards with configuration in a wide panel; System Integrations gets the shared header (its body is unchanged for now). Permissions and settings are unchanged.
- **Web: Agents, Orchestration and Workflows are galleries with a wide tabbed detail panel (Phase 153).** Agents get role chips and Overview / Run / History tabs, with *Chat as* and the editor in the panel and recent runs below the grid. Orchestration teams get run-mode chips and Run / Profile / Members tabs, with team creation and Swarm Defaults in the panel. Workflows get status chips, starter goals, Plan / Journal tabs and Run, Export and Cancel in the footer. The panel can expand to full width. Behaviour and permissions are unchanged.
- **Web: Memory is a paged, tabbed page, and the memory stores page on the server (Phase 153).** Notes, Patterns, Instincts and Summaries each get search and a pager (12/24/48 per page) backed by new `PageRequest`/`PagedResult` types; `IMemoryStore.PagePatterns/PageInstincts/PageSummaries` and `IWorkspaceService.PageMemoryAsync` count, search (LIKE-escaped) and slice in SQL, so a large memory no longer loads whole. No schema change. Also new: `TabStrip` and a wide, expandable `SideDrawer` mode for the Agents, Orchestration and Workflows screens.
- **Web: Tools, Code Templates, Documents, Artifacts and the user template lists are galleries (Phase 153, slice 2).** Each now uses the shared header, search, category chips, paging and side drawer instead of the list-and-details split: Tools (parameters table, raw schema folded away), Code Templates, Tool Templates, Document Templates, Documents (*Chat to create*, the manual JSON generator and the fields table in the drawer) and Artifacts (file and folder cards, with the Markdown, PDF and code previews, downloads and zip links in the drawer). Permissions are unchanged. Memory is next; it needs server-side paging first.
- **Web: shared screen patterns and the Skills gallery (Phase 153, slice 1).** New shared components `PageHeader`, `Gallery`, `Pager` and `SideDrawer` (title and count, search, category chips with counts, a paged card grid, and a side drawer that opens over the page and closes with Esc). Skills is the first screen on them: cards instead of the list-and-details split, *Use in chat* (opens a new chat with the skill's `/trigger` typed in), admins keep Edit, Copy as new and Delete, and everyone else sees "Managed by your admin". Search and the chips cover the whole list, not just the visible page. The other Knowledge screens, Agents and Admin follow on the same components.
- **Session kind and run status (Phase 154, data layer).** Migration **V051** adds `sessions.kind` (`chat`, `agent`, `team`, `swarm`, `workflow`, `webhook`) and `sessions.run_status` (`running`, `waiting`, `done`, `failed`, `cancelled`), so the upcoming History page can filter and page by kind and status in SQL. Additive only: existing rows are backfilled (swarm, team and ad-hoc agent runs and workflows that own their conversation from their run records, agent-bound chats, and `webhook:` conversations); a chat that launched a run or is linked to a workflow stays a chat. The sidebar labels (Phase 133) are unchanged. New conversations default to `chat`; run and workflow conversations are stamped when they start and their status follows the run. `GET /v1/sessions` returns `kind` and `run_status` (older clients ignore them). Postgres gets the same columns in `PostgresSchema.sql` and a Supabase migration; runs on Postgres sessions don't mirror their status yet (Phase 134).
- **Runs are filed where they start (Phase 154, data layer).** A team or swarm run, or a workflow, that gets its own conversation is now filed in the project and folder it was started from (`X-Project-Id` and `X-Folder-Id` on the API) instead of always landing in "No project". With no project it stays in "No project"; a folder that is gone or in another project leaves the run unfiled but never fails it.
- **Team and Private projects (Phase 149, slice 1).** A project is now **Team** (every member of the workspace can open it) or **Private** (only its members, plus workspace admins). The person who creates a project is its **Lead** (there is no owner column); only the Lead can switch Team ↔ Private. Switching to Private keeps exactly the people the Lead picks plus the Leads, and nobody is added silently. A conversation's own Private flag never changes when a project's visibility changes. Existing projects: one with explicit members migrates as **Private** (it was already restricted to them), one without as **Team**; neither has a Lead until a workspace admin appoints one.
- **Folders live inside a project (Phase 149, slice 1).** Conversation folders can belong to a project; names are unique per project, nesting depth and cycles are checked within one project, and a folder can't be moved under a folder of another project. Every folder that existed before stays a top-level "No project" folder; nothing is rewritten.
- **Moving a conversation between projects (Phase 149, slice 1).** A move sets the project and folder together and never changes the conversation's Private flag. Moving a Shared conversation somewhere more people can open it (for example out of a Private project into a Team project) is refused until the caller confirms, or chooses "Move and make it Private". You can only move your own conversations, and only into projects you can open.
- **API and SDK for Team/Private projects and project folders (Phase 149, slice 2).** New endpoints: `PUT /v1/projects/{id}/visibility`, `POST /v1/projects/{id}/visibility/preview` (who would lose access), `POST /v1/projects/{id}/lead`, `GET /v1/projects/{id}/delete-impact`, `PUT /v1/sessions/{id}/project` (move a conversation to a project; `409 confirmation_required` when it would widen who can read it, or send `confirm_widening` / `make_private`) and `GET /v1/sessions/{id}/move-impact`. `POST /v1/workspaces/{wid}/projects` takes `visibility` and makes the caller the Lead; folders carry `project_id`, and `POST /v1/session-folders` takes it. **144 HTTP endpoints** (was 138). The existing session-folder routes keep working unchanged. `@sovrant/sdk` gains the matching types and methods (`setProjectVisibility`, `previewProjectVisibility`, `appointProjectLead`, `getProjectDeleteImpact`, `moveSessionToProject`, `getSessionMoveImpact`). Web in remote mode gets the same behaviour through `RemoteSessionFolderStore` and a new `RemoteProjectConversationMover`.
- **Web: projects in the sidebar, a Chat | Agents toggle and a new top bar (Phase 149, slice 3).**
  - **Sidebar:** the rail starts with a **Chat | Agents** toggle, then Home, a **New chat** row (**Studio** in Agents mode; `Ctrl N`), Knowledge and Admin. Projects is no longer a nav group. Chat mode lists **Projects** (pinned first), each with its own conversations and your optional folders (collapsed unless they hold the open conversation), an "All conversations" row, a "New project" row, and date-grouped **Recent** for conversations in no project. There is no project switcher: clicking a project, one of its folders or one of its conversations makes that project current, and "+" on a project (or New chat) starts a conversation in it, filed there on its first message. Agents mode lists the agent library and your agent sessions grouped by status (Needs you, Running, Done).
  - **Top bar:** one wide **global search** (conversations and projects; `/` focuses it) and, only for people in more than one workspace, a **workspace picker**. The model and integrations pickers moved out of the top bar to the **chat composer** and beside the Run buttons on Orchestration, Workflows and Agents.
  - **Move:** the Move dialog is now a project-and-folder picker; moving a Shared conversation somewhere more people can open it asks first ("Move and make it Private" or "Move and keep it Shared"). Drag a conversation onto a project or folder to move it; a folder can only move within its own project. New project dialog (Team or Private). The chat header shows the project and whether it is Team or Private.
  - **Not yet in this slice:** bulk select, the `G` keyboard sequences, and search results for artifacts and memory.
- **Web: the project page (Phase 149, slice 4).** Clicking a project's name in the sidebar (or its crumb in a chat, the search, or the palette) opens `/projects/{id}`: a header with Team/Private, the Lead, conversation counts and last activity; tabs for **Conversations** (yours plus teammates' Shared ones; All / Mine; folder names only on your own rows), **Artifacts**, **Documents** (generated documents are artifacts with an office/PDF extension), **Memory** and **Settings**. Settings holds the name and description, **who can open it**, members and archive/delete. Only the project's **Lead** can switch Team ↔ Private; switching to Private opens a confirm step listing everyone in the workspace so the Lead picks who stays ("N of M people will lose access"; nobody is added silently), and a project with no Lead tells a workspace admin to appoint one first. **Delete** is behind the ⋯ menu and shows exactly what will be removed (conversations that move to "No project", artifacts and generated documents, memory, folders, members) before anything is deleted. `/projects` is now a list with Active / Archived filters.
- **Web: one Workspaces page with two tabs (Phase 149, slice 4).** *Models & integrations* (the old admin page) and *Members & admin* (the old `/workspaces` page: create a team workspace, members, delete). `/workspaces` redirects to the second tab.
- **Web: first-project explainer, command palette entries and a shortcuts sheet (Phase 149, slice 4).** On an empty chat, someone with no projects sees "Keep related work together" (Team vs Private, a one-step create, and "Skip — keep chatting without a project", which is remembered). `Ctrl K` now also lists every project ("Switch to …"), "Show all conversations", "Show conversations with no project", "New conversation in …", "New project…", "Open project page" and "Switch sidebar to Agents". `?` (when you aren't typing) opens a shortcuts sheet.

### Changed

- **Web connected to a Server signs in each person separately.** Each browser is its own user with its own token and connection, and the Users page works there. Web no longer reads `SOVRANT_API_TOKEN`.
- **License Change Date moved to 2029-12-30** for this version. Earlier versions keep theirs.
- **Server listens on this machine only.** Set `SOVRANT_BIND=*` (or one IP address) if apps connect to it from other machines or through a container's port.
- **Commands don't get Sovrant's own keys.** Commands that tools run no longer see `OPENAI_API_KEY`, `LLM_API_KEY`, the other provider and search keys, or `SOVRANT_*` secrets from the environment. A command that needs one has to be given it.
- **PowerShell** is offered only where it is installed.
- **Server: a turn runs on the caller's own model pick.** No model is picked for anyone, admins included: without a pick (or a `model` in the request that an allowed provider has), a chat, webhook or run is refused. Pick one with `PUT /v1/users/me/model` before upgrading scripts that relied on the Server's configured model.
- **Knowledge is your own material.** Code Templates, Documents and Tools leave the menu, and **Skills** now shows only your team's own. Nobody can change what Sovrant ships, admins included. Code and document templates a team had edited or added become Library pages, and a skill that took a built-in's name is renamed with "-yours". The Documents fill-in form is gone: ask for a document in chat.
- **Build and test tools.** Tests run on xunit v3 (4.0.4; the UI tests stay on 3.2.2, which Avalonia's headless runner requires). The JavaScript SDK uses TypeScript 7, tsup 9 and vitest 5; `tsc` writes its type files. CI uses current GitHub Actions.
- **Chats work in their code folder and check what they change (Phase 165).** Commands, searches, relative paths and Git use the folder marked **Save here** (or the first one), and `AGENTS.md`, or `CLAUDE.md`, at its top is followed. After a reply changes source files, Sovrant builds and tests them itself, through the usual command rules and approvals, and a **Checks** card shows what each command returned; a failure gets two tries at a fix, and a line between the answers says that a check failed. Replies that work with files get 50 rounds and 15 minutes, and offer **Continue** at the limit. Both can be turned off under **Settings > Code**. The command line keeps the current directory.
- **MCP SDK 2.5.0.** Sovrant now speaks the 2026-07-28 version of the Model Context Protocol and falls back for older clients and servers. The HTTP endpoint at `/mcp` keeps sessions as before.
- **Packages updated.** Minor and patch updates, among them Avalonia 12.2.2, Markdig 1.8.0, Scriban 7.7.0, BlazorMonaco 3.5.0 (Monaco 0.55.1) and the stable System.CommandLine 3.0.1. The warning icon and the Web delete icon follow Lucide's new names. PDFsharp stays on 6.2.4, because 6.5 moves it from MIT to AGPL-3.0.
- **On Web and Server, only admins control folders (Phase 167).** **Governance > Code folders** is where an admin adds folders on the server and says which projects, which people, or everyone outside a project may work in them, and which one gets new files. Everyone else, project Leads included, sees folder names and can't add, change or remove any. Folder questions no longer appear in chat, and with no folder given, new documents and code are kept with the task's files. One reply at a time changes files in a folder. **This removes access people had:** folder lists and folder approvals set before stop applying, and an admin can add or dismiss each old list in Governance. The **Turn the limit off** choice is gone on Web. Desktop is unchanged unless it is connected to a server.
- **Sovrant runs on .NET 11.** Building and running it now needs .NET 11.0.1 or later (SDK 11.0.101 or later, set in `global.json`); .NET 10 is no longer enough. The Microsoft packages move to 11.0.1, which brings SQLite 3.53.4. Releases before 10.0.16 and 11.0.1 have known `System.Text.Json` denial of service holes.
- **Desktop numbers a workflow's steps from 1**, as Web does.
- **Plan mode ends only when you approve a plan (Phase 152).** The model could leave Plan mode on its own. Now it has to show its steps and you decide; if you work in Plan mode, it comes back after that reply. Where nobody can answer (the Server API, CI), Plan mode stays on, unless prompts are turned off there.
- **Desktop shows more of a reply's formatting (Phase 152).** Bold, links and code inside tables, struck-out text, task lists, footnotes and lists that don't start at 1 now show as on Web. Only web and mail links open from the app; others show as plain text. On Web, the *Copy* button on code blocks works again.
- **The chat starters work (Web and Desktop, Phase 159).** Asking for a team, swarm or workflow in chat now offers the tools for it. What chat makes belongs to the person who asked, so it shows in their Workflows and activity. A swarm turned on in Orchestration runs without a restart, and its answer includes what the agents wrote. **Allow for this turn** and the pause of the reply timer during an approval now hold for the whole reply. Three starters that chat cannot finish (a custom agent, a pipeline, an MCP server) open the right screen instead. The cards stay hidden until they have been run against real models.
- **Changing a password while connected to a server works.** It used to report success without changing anything. After too many wrong tries it asks you to wait, like signing in does.
- **Switching provider keeps your max tokens (Web and Desktop).** Picking a model or provider used to replace it with the provider's own.
- **Verify asks like a shell command.** It runs the project's build and test commands, so it now needs approval wherever Bash does.
- **Sign-in, health check and upgrades.** `/health` no longer returns the database path or error text. "Pending" and "disabled" messages appear only after a correct password. The Web app sends a Content-Security-Policy. A changed model key is picked up within 30 seconds. The SQLite native library is updated.
- **Credential key and approvals.** The encryption key moves from the database to `~/.sovrant/credentials/.keystore` on first use, so back up that file too and copy it to every server that shares a database. Default mode now asks before any tool that changes things, and only admins can turn approval prompts off on Server and Web.
- **Pages that don't work while connected say so (Web and Desktop).** Pages that would have shown the app's own data instead of the server's say they aren't available. Chat, Projects, Settings and Help work, and so do the pages listed elsewhere in this release. Only `/clear` and `/help` run as slash commands, and the server picks the tools.
- **"Allow for turn" is gone from shell commands (Web and Desktop, Phase 161).** It allowed every command until the reply ended. The new choices cover one command. Where it is still offered (the CLI), it no longer covers commands that are asked about every time.
- **New projects ask before using a folder on disk (Phase 161, part A).** Projects made before this, and people who set no folders, keep working without a limit. Where nobody can answer (the Server API, CI), a new project's file tools are refused until its Lead sets `folders.on_disk` with `PUT /v1/projects/{id}/config`; only the Lead can, and each folder is checked.
- **The chat header is one line (Web and Desktop, Phase 161).** It holds where the conversation is filed, the Folders chip, Private or **Shared** (it said Public), and a ⋯ menu with Move and Open project.
- **Sovrant does not save into system folders (Phase 161, part A).** Writing to a folder the computer needs, such as `/etc` or `C:\Windows`, is refused even with no folder limit. An admin can allow a folder in Governance.
- **Commands that delete system folders are blocked (Phase 161, part B).** Deleting a folder the operating system needs, such as `/etc`, `/usr`, `/System`, `C:\Windows` or a whole drive, no longer runs at the Standard and Strict levels. It covers `rm -r`, PowerShell `Remove-Item -Recurse` and cmd `rd /s` or `del /s`, also behind wrappers, `..` and variables such as `%SystemRoot%`. People's own files inside `/home`, `/var`, `/opt`, `/usr/local` or `C:\Users` are not affected.
- **Dangerous commands are blocked by default (Phase 161, part B).** At the **Standard** governance level, which is the default, a dangerous command used to run and only add a warning to its result. It no longer runs, and the agent is told why. This covers deleting everything (`rm -rf` on `/`, `~` or the current folder), force pushes to main or master, `git reset --hard`, dropping or truncating data through a SQL client, `chmod 777`, disk formatting and shutdown commands, plus anything listed in `governance.blocked_commands`. Text that only mentions one of these (`grep shutdown`) or removes one folder (`rm -rf ./build`) still runs with a warning. Strict and Minimal are unchanged. **On upgrade:** set the level to Minimal to go back to never blocking; that also turns off the other governance warnings.
- **The six starter cards on the new-chat welcome are hidden (Web and Desktop, Phase 159).** "Create a custom agent", "Build a team", "Design a swarm", "Set up a workflow", "Orchestrate a pipeline" and "Connect an MCP server" are plain prompts that have not been proven end to end, so they are off until each is tested (one switch, `StarterPrompts.Enabled`). The "What Sovrant can do" cards stay.
- **Deleting a folder asks first (Web and Desktop).** The confirmation says where its conversations and subfolders go (up one level) and that no conversation is deleted. Mocks updated (`#delfolder`).
- **Platform Integrations is a card gallery with a side drawer (Web and Desktop).** Connected servers and the Gallery of integrations are cards (Gallery grouped by tier); a card, or **Add MCP server**, opens the detail in a drawer. The connect, OAuth, retry, environment-variable, trust-rule and remove logic is unchanged and only moved. Adding a server now opens its detail so the connection result and next step are shown. Real OAuth was not exercised (no provider account).
- **Web: settings-style pages use the whole window.** Projects, Settings, Governance, Admin, Memory, Workspaces, Trust Boundary, System Integrations and Diagnostics were capped at 720-800px wide, which left a large empty area on the right of a desktop-width window. The cap is gone, so they fill the content area (the Home overview keeps its centred guide layout).
- **A project's explicit members no longer restrict a Team project by themselves.** Before, any project with at least one member was members-only. Now only **Private** projects are, and existing member-restricted projects were migrated to Private so nobody gains or loses access.
- **Deleting a project moves its conversations to "No project"** and removes its folders, config, members, project memory, **artifacts and generated documents** (conversations are never deleted). The database part is one transaction; the files follow it. Before, deleting a project left its conversations and artifacts behind. `GET /v1/projects/{id}/delete-impact` says exactly what a delete will remove or move, so the confirm step can show it. The project's Lead (not only a workspace admin) can delete it.
- **Private projects stay private everywhere (Phase 149, slice 2).** A project's list entry, details and artifacts (list, download, delete) are available only to people who can open the project; the Projects list no longer shows Private projects to people who aren't members (workspace admins still see them).
- **A project's Lead can manage its members.** Adding and removing members, and appointing a Lead, no longer need a workspace admin (admins still can).
---

### Removed

- **Automatic model switching.** Sovrant now uses only the provider and model you chose. Gone: intent-based model tiers, the free-models-only mode, the `SOVRANT_INTENT_ROUTING`, `SOVRANT_FREE_MODELS_ONLY`, `SOVRANT_ROUTING_*`, `SOVRANT_TIER_MODELS` settings, the `sovrant router` commands and the workspace **Intent routing** switch. Smart routing returns later as its own designed feature (roadmap Phase 168).

### Fixed

- **Commands stop when they should.** A timeout or cancel stops the command and everything it started, output keeps its start and end, a program left running no longer hangs the chat, and a command waiting for typing gets end of input.
- **File tools.** Editing through a link changes the file it points to, searches skip folders they can't read and looping links, pipes no longer hang, binary files are not dumped, large files can be read in parts, and notebooks with either form of cell text can be edited.
- **Code templates** for .NET and the Node monorepo build and pass their tests, and Kotlin, Python, Ruby and Lua list the right commands.
- **Code intelligence** (definitions, references, rename, diagnostics) now starts the language server and sends it the file.
- **Worktrees.** Commands run in the new worktree after `EnterWorktree`.
- **Web search** says when nothing was searched instead of answering from the model's memory.
- **Background tasks, swarm status and teams** are listed for the person they belong to.
- **Built-in skills** name tools and agents that exist and say how to load them.
- **First start.** Two copies of Sovrant starting for the first time at once no longer collide over the encryption key file.
- **Clearer messages.** `/mcp` points to the Integrations page, and the no-model message says what to do on the command line. The README lists the commands.
- **Command line: settings that did nothing now work.** `/cost` counts the session, `--no-stream` and `--no-color` (or `NO_COLOR`) take effect, piped output has no control codes, a misspelled `--permission-mode` is refused, and `/permissions <mode>` says how to change it.
- **Command line: a step nobody could approve fails the command.** Without a terminal, a tool that needs approval says so and the exit code is 1.
- **Command line: errors in words.** Common mistakes print a sentence instead of a stack trace (`SOVRANT_LOG_LEVEL=Debug` shows the trace), and `document` says it isn't available while connected.
- **Command line: `connect` checks the address.** It switches only when a Sovrant server answers there.
- **Command line: uses the provider set up in Desktop or Web.** It takes the account signed in with `sovrant login`, or the only account that has a provider. With several and no sign-in, it asks you to sign in.
- **Server: saved files are listed and downloaded.** The artifacts API came back empty for files a chat had just saved.
- **Server: a failed chat reply says so.** Without streaming, a failed turn answered `200` with no text; it now answers `502` with the error.
- **Server: settings changed with `PUT /v1/config` apply and last.** A changed model now applies to new turns, and changes survive a restart.
- **Server: browser apps can rename and move.** `PATCH` is allowed from the permitted origins.
- **A chat with an agent follows it on a server too.** A Sovrant Server ignored the agent of a conversation, so connected Web and Desktop apps, and API clients, got a plain chat. The server now applies its own agent of that name, instructions and tools, on every way to send a message. `PATCH /v1/sessions/{id}` takes `agent_name` for a new conversation and `GET` returns it.
- **A chat with an agent uses only that agent's tools.** The tools on an agent's list now apply when you chat as that agent, as they already did when it runs a task. An agent with no list still has every tool, and integrations you tick in the chat stay available. On Desktop, a reopened chat also keeps following its agent.
- **Desktop: approving a command or folder works again.** The card for an action already listed in the reply showed no command and its buttons did nothing.
- **Web: "Chat as" an agent uses that agent.** The new chat dropped the agent and answered as a plain chat.
- **Stop closes what was waiting.** An approval still open when you press Stop loses its buttons and is no longer reported as declined by you, and on Desktop a reply stopped before its first word says "[Stopped]".
- **Integrations are opt-in in chat.** With none ticked, a chat was still sent every connected server's tools. Now it gets none until you tick one, and the general tools that reach a server by name respect the same choice. If you relied on the old behaviour, tick your integrations once.
- **Command line: `swarm` shows its answer.** It printed only a status line. It now prints what the agents wrote and the quality gate's reasons, exits non-zero when tasks don't finish, explains a failed plan in words instead of crashing, and reads a new `.sovrant/swarm.json` on the first run.
- **Command line: chat works when connected to a server.** `prompt`, `--ci` and the interactive chat failed or crashed after `sovrant connect`. They now run on the server and ask you here before anything that needs approval; `--ci` refuses those. While connected, the chat has `/help`, `/clear`, `/exit` and your project commands, and `status`, `swarm`, `--model` and `--provider` say they need local mode.
- **Command line: `--ci` stays in its folder.** File changes outside the folder you run it in are now refused, as are commands that name a path outside it. This is not a sandbox: a script can still write elsewhere.
- **`mcp-server` stays in its folder.** As with `--ci`, file changes outside the folder it is started in are refused, as are commands that name a path outside it. Folder rules now also refuse tool calls made directly over MCP or by swarm agents.
- **Command line: a reply with `{` or `}` no longer crashes it.** Most replies containing code did.
- **Command line: `logout` signs out of a server.** It said "Logged out" and kept you signed in. It now ends the session on the server and removes the stored token.
- **Command line: `--ci --permission-mode plan` is read-only.** `--ci` replaced plan mode, so commands and edits still ran.
- **Command line: piped input ends, and a pasted block stays whole.** `echo hi | sovrant` never exited, and pasting several lines sent only the first.
- **Small screen faults.** A refused action no longer shows stray asterisks, an approved action counts once, the model menu shows a custom provider by its name, Desktop says Workflows, and Escape closes the Export window.
- **Approval cards are readable.** Approving a document showed the raw input with internal ids. Web and Desktop now show labelled lines such as the format, file name and the start of the text.
- **A clarifying question stands on its own.** For an unclear first message the model was still called, and its reply ran into the question. Now only the question is shown, and your answer goes to the model.
- **The API server no longer streams unless asked.** A `/v1/chat/completions` request without `stream` got a stream; it now gets one JSON reply, as in the OpenAI API. Send `"stream": true` to keep streaming.
- **The command line reports failure.** A failed command or request exited with code 0, also with `--ci`, and log lines were mixed into the output. Failures now exit non-zero and logs go to stderr.
- **A new Web install shows its provider straight away.** With `LLM_API_KEY` set, the first admin saw no providers until the server was restarted.
- **Plain requests get tools.** The first message of a chat only got tools if it matched certain keywords, so "What is in notes.txt?" or "Make me a PDF invoice" could not be carried out. Tools are now offered for every message except a greeting or thanks.
- **Web: document links open, and Artifacts lists saved files.** A file's link from a chat or tool result returned not found, and the Artifacts page showed none of them.
- **No fallback model on a shared server.** A member whose pick wasn't available used the workspace's default model, or the first allowed one. Now no model is set until they pick one the workspace allows. The **Default model** setting for personal workspaces is gone, and `LLM_BASE_URL` also applies when the key is already stored.
- **No model is picked for you.** With no model chosen, Sovrant used `gpt-4o-mini`. It now says no model is set and sends nothing. Set one in the model menu, with `SOVRANT_MODEL`, or with `--model`.
- **Your chosen provider and model are used everywhere.** The command line now talks to the configured provider instead of the built-in default address, and `--model` is no longer replaced by the saved default. In Web, **Run now** on an agent and team runs use your own provider and model, as chats do. A conversation whose provider has been removed now says so instead of going to another one.
- **Web: New agent opens.** Agents > New agent ended the page's connection.
- **`sovrant mcp-server` starts.** It was missing the agent services and read the database before creating it.
- Redaction no longer replaces digits inside a generated id (such as a team id) with a phone, social security or card placeholder, which left the id finding nothing.
- **Web: after sending with Enter, the Send button could send the same message again.** The box looked empty but still held the words.
- **Word and PowerPoint files keep their tables, nested lists and links.** A table came out as the text `Markdig.Extensions.Tables.Table`, items under a list item were dropped, and link addresses were lost. PDFs keep nested lists too.
- **Code search finds files in subfolders.** `Grep` with a filter such as `*.cs` only looked at the top folder. `Grep` and `Glob` now skip version control, package and .NET build output folders unless the path or pattern names them.
- **Reading a file starts at the line asked for**, instead of the one after it.
- **`Edit` no longer changes the wrong place.** Text that appears more than once is refused unless `replace_all` is set. It works on files with Windows line endings, keeps the byte-order mark, and leaves files that aren't UTF-8 or UTF-16 alone. `Edit` and `Write` keep a script executable.
- **The agent is told to put project files on disk.** Its instructions said both to save code as an artifact and to use `Write` only for existing files.
- **Replies appear as they are written (Web, Desktop, CLI and Server; Phase 152, slice 1).** Each response used to arrive in one go. A passing provider error is retried silently only before the first word; after that the text stays and the break is reported. Both apps keep the newest text in view unless you scroll up.
- **The agent finishes its work.** Three rounds with the same tool ended the turn with no answer, even when each call was different. Now it stops only when the same call keeps giving the same result, or after 20 rounds, and then still answers with what it has.
- **Unfinished replies say so.** A reply cut off at the length limit, or whose connection dropped, looked complete. Finished work is kept when a turn fails or is stopped, so you can say "continue".
- **Stop works on every reply (Web).** It only stopped the first reply of a chat; later ones kept running and could write into the next answer. A new message now waits until the stopped reply has ended (Web and Desktop).
- **Tokens and cost cover the whole turn.** Only the last request was counted, and a failed turn not at all.
- **Provider quirks.** Several tool calls in one reply no longer merge into one with some OpenAI-compatible servers, and errors that arrive part-way through a reply are shown with the provider's own message.
- **A chat with a chosen agent works like any other chat.** It was built separately and lacked several services; sub-agents, teams and swarms now share the same construction.
- **Teams and swarms do what they report.** Every member of a team works (a team without task splitting used to run one generic agent), blocked tasks wait and run, a run counts as completed only when all its tasks did, unfinished tasks are listed with the reason, cancelled runs are recorded, and tokens and cost are the real ones. A team run can use more of your model than before, because all members now work.
- **The CLI starts again.** It crashed on launch while closing its first database connection, and then refused to chat even with a key saved by `sovrant auth set llm`.
- **Knowledge templates on Postgres.** Loading skills and templates before the tables exist no longer throws.
- **Saving no longer fails after a health check on an idle app.** With SQLite, a health check that opened the database first could make every later write fail with "attempt to write a readonly database". Read-only connections now have their own cache.
- **"Generate plan first" uses the model you picked (Phase 162).** It used the install's default model, so on Web it often could not reach one. When the model gives no usable plan, the one-step plan that repeats your goal now says so, and why, on Web and Desktop.
- **A workflow created with "Generate plan first" never runs before someone has reviewed its plan (Phase 162).** If planning failed, was cancelled or took longer than the Server's scheduler tick, the scheduler could make its own plan and run it at once. Such a workflow now waits for a person from the moment it is created. A failed plan is marked **Failed** with the reason, on the Web and Desktop Workflows pages and in the API's events, and running a workflow that has no plan yet is refused (`409`).
- **Web and Desktop open again when connected to a server.** Desktop closed at startup and Web showed an empty page after sign-in. Old conversations also open with their messages, and only your own are listed for a server admin.
- **A server that stops answering no longer closes Desktop.** Both apps say that the server can't be reached and carry on when it is back. Desktop asks to sign in again only when the server refuses the sign-in.
- **Server uses the configured provider address.** `LLM_BASE_URL` was read but requests still went to `api.openai.com`.
- **Swarms that skip approvals, and tools called over MCP, now follow the command rules.** Both ran tools directly, so a blocked command could still run there.
- **Desktop asks for approval again.** The runtime's default, which refuses every approval, replaced Desktop's own prompt, so any command that needed approval was refused as "denied by the user" without anyone being asked. The approval card now appears. Questions an agent asks also reach the chat instead of being dropped.
- **Every way to run a command asks for approval.** Only `Bash` did. An agent could skip the approval card by using a background task (`TaskCreate`), `PowerShell` or `REPL`. Plan mode now blocks these too, as it does `Bash`.
- **A blocked command no longer asks for approval first (Web and Desktop).** People were asked to allow a command that was then blocked anyway.
- **Web: the Minimal governance level can be chosen.** Web offered "Permissive", which is not a level, so picking it failed to save. A level saved on Desktop is now also shown correctly on Web.
- **Disguised dangerous commands are caught (Phase 161, part B, first slice).** The check compared text only, so an extra space (`rm  -rf /`), reordered flags (`rm -fr /`, `git push origin main --force`) or a wrapper (`FOO=1 git push --force main`) could get past it. It now also reads the command the way a shell would: inside quotes, chains, substitutions, `VAR=x` prefixes and wrappers. Everything caught before is still caught, and `governance.blocked_commands` works the same way. Background commands (`TaskCreate`) are now checked too. A guardrail, not an OS sandbox.
- **A project or folder can be closed again.** Desktop: clicking the selected project closed it and reopened it at once, so it only flickered. Web and Desktop: a folder holding the open conversation no longer reopens when the list reloads.
- **Activity gaps closed (Phase 154).** "Everyone's public" has a **Person** filter (Web and Desktop). Web rows gained **Move…**, which Desktop already had, and in Agents mode Web's "All activity →" now opens narrowed to agent runs, as Desktop does.
- **Light-theme contrast pass on Web (Phase 153).** Scanned 20 routes in the light theme and sampled the dark one with a contrast script (text under 4.5:1, disabled controls excluded). The only real failures were the small counts on filter chips and tab strips (opacity `.6`, about 2.9 to 3.1:1), now `.85`. Desktop's active chip and pager text now use a new `BrandText` colour (`#4F37A6` light, `#A996F0` dark) instead of the brand fill colour, as Web already did. Mocks updated.
- **Desktop dark theme: muted and secondary text are readable.** Muted text was `#666666` (3.2:1 on the rail, 2.5:1 on cards) and is now `#9E9E9E`; secondary text is `#B8B8B8`, the same values Web already used. The light-theme Planning icon blue is deeper (`#2563A0`, 5.2:1 instead of 3.4:1) and the dark one lighter, through a new `--info-text` token on Web; mocks updated.
- **Desktop: "All activity →" from the Agents-mode rail opens Home > Activity narrowed to agent runs** (Chat mode still shows everything).
- **Desktop: the collapsed-rail flyouts close after the click finishes**, the same way the workspace picker now does. The picker bug could not be reproduced for these flyouts in the headless harness, so this is a precaution.
- **Desktop: picking a workspace in the top bar now sticks.** Choosing another workspace silently fell back to Personal: closing the popover inside the click removed the row's parameter before the command ran. The popover now closes after the pick.
- **Drag a conversation onto, or between, the conversations inside a folder (Web and Desktop).** Before, only the folder or project row itself accepted a drop; dropping on a conversation inside it showed a stop sign. It now files the conversation in that folder (or project). Rebuilds of the list are held until a drag ends.
- **Agents mode: the agent pages are a sub-menu of the Studio row (Web and Desktop).** Agents, Orchestration and Workflows open under the row (clicking anywhere on the row shows or hides them; they open on their own while you are on one of those pages), instead of a list under the nav, so the project and session list gets the space. The design mocks (`docs/design/web.html`, `desktop.html`) and README show it the same way.
- **Search works on both apps.** Desktop: the top-bar search box did nothing when clicked (only Ctrl K opened it); it now opens the palette, focuses the box, lists New project / New chat and the rest when empty, and keeps a fixed width while you type. Web: letters typed quickly were dropped (the box was re-filled from the server while you typed), and only whole words in message text matched; it now finds chats by any part of the title too.
- **Desktop: a chat inside a project shows its project in the header** ("test › Chat") instead of "Unfiled".
- **A new chat started in a folder is filed in that folder (Web and Desktop).** It used to be filed at the project's top level (runs already went to the folder). If the folder has been deleted meanwhile, the chat goes to the project's top level instead of staying unfiled. Checked in running Web and Desktop windows: the chat appears in the folder at once and never under Today / "No project" first.
- **Agents mode: everyone sees the same "Studio" row (Web and Desktop).** It folds Agents, Orchestration and Workflows under it. Only admins see the button that creates an agent, on the Agents page; members don't get a different label or icon.
- **Desktop: "Team" and "Private" are centred on their buttons in the New project dialog.** They were pushed to the left edge.
- **Desktop: a new chat started in a project no longer flashes under "Today" / "No project" first.** It was filed into the project only when the whole reply finished, after the sidebar had already listed it; it is now filed at the first message, before the sidebar refreshes (as Web already did).
- **Web: Home > Activity returns to the top when you change page or page size.** It stayed scrolled down, so page 2 opened mid-list (the same fix as on Desktop).
- **Desktop: the new-chat welcome no longer runs under the message box.** At the default window size, and especially with no projects yet (the extra "Keep related work together" card), the "What Sovrant can do" cards were drawn underneath the composer. The welcome now scrolls above it.
- **Desktop History / Activity returns to the top when you change page.** It used to stay scrolled down, so page 2 opened mid-list.
- **Desktop: members can use a skill in chat.** The skill drawer has *Use in chat* (opens a new chat with the skill's trigger), as on Web; editing stays admin-only.
- **Low-contrast text on Web (dark and light).** The dark theme's grey text and the brand and status colours used as text were below 4.5:1 in places (Home cards, Activity, rail, badges). Text now uses new `--text-*`/`--brand-text`/`--status-*-text` colours; fills and icons are unchanged. All main pages measure at 4.5:1 or better in both themes.
- **Desktop remembers light or dark.** Dark Mode only switched the theme in memory, so every launch started dark again. The choice is now stored per person and applied at sign-in.
- **Desktop: agent, skill and tool details are readable in the light theme.** The text in those drawers was drawn in a light grey that is invisible on white; it now follows the theme and redraws when you switch.
- **Desktop: green, orange and red status text is readable on the light theme** (new `StatusPassText`, `StatusWarnText` and `StatusFailText`; dots, icons and fills keep the bright colours).
- **Desktop Governance can change the governance level** (Minimal, Standard, Strict), saved at once like Web. It was display-only, and the old save code would have written Minimal back as Standard.
- **Light theme: small text is readable (Web, Desktop and the design mocks).** The muted grey (`#999999`) measured 2.4:1 on the light rail, so labels such as PROJECTS, OVERVIEW and RECENT were hard to read. Muted text is now `#5F5F5F` (5.3:1 on the rail) and secondary text `#4D4D4D`, so the two still differ. On Web the bright status colours used as badge text (about 2 to 3.7:1 on their tint) now have deeper light-theme shades: Activity and Diagnostics status badges, the row menu's Delete, the rail's green run status, the active chip and the active nav item. Checked by measuring computed colours on Activity, Governance, Skills, Providers, Users, Diagnostics and Agents. Not changed: the dark theme's muted grey (about 3.2:1 on the dark rail), Desktop's status colours in the light theme, and a few near-misses (4.3 to 4.4:1).
- **"Is this path inside that folder?" is now exact, and follows the file system's case rule (Linux).** The artifact store, the Web artifact download route and the write-file tool each used a case-insensitive prefix test with no separator boundary, so `/data/artifacts-other/x` counted as inside `/data/artifacts`, and on Linux `Artifacts` matched `artifacts`. A new `PathGuard.IsUnder` resolves `..` and mixed separators, requires the match to end at a separator, and compares ordinally on Linux and ignoring case on Windows and macOS. The Web download was the one a client could reach (it does not reject `..` before the check).
- **Desktop "Download run zip" works on Linux and macOS.** It always launched `explorer.exe`. A shared `FileReveal` now picks Explorer, Finder or the default file manager, and passes the path as an argument instead of building a quoted string; the document "reveal in folder" command uses it too.
- **Diagnostics shows each path in one style (Web and Desktop).** Database, artifacts and log paths came from the environment or `.env` exactly as typed, so one screen could mix `C:/Users/me/data` with `C:\Users\me\.sovrant\logs`, or show a relative path or a `~`. A new `DisplayPath.Normalize` turns each into one absolute path with the separators of the machine it runs on (backslashes on Windows, forward slashes on Linux and macOS), expands `~`, resolves `.` and `..` and drops a trailing slash. It is display-only; the stored setting is untouched. The "database not found at …" messages on System Integrations use it too.
- **Desktop Artifacts grouped every run into one folder.** The scan assumed `{workspace}/{project}/{run}/file` but the store writes `{workspace}/projects/{project}/artifacts/{run}/file`; it now reads the real layout (Download .zip and Open folder use it too).
- **Migration checksums no longer depend on line endings.** The same migration hashed differently when built from a Windows (CRLF) checkout than from a Linux (LF) one, so a database migrated by one build could fail the drift check under the other. The check now accepts any line-ending form (any other edit is still drift), new checksums are recorded over LF text, and a `.gitattributes` keeps migration SQL LF on every platform. Existing databases need no action.
- **Removing a project member failed for every email-style user id.** The route rejected any id containing `@`, and user ids have been email addresses since V043. It now accepts email-style ids (`InputValidation.IsValidUserId`).

---

## [2.1.0] — 2026-10-21

> **Multi-user Web (Phase 145, GitHub #32).** Embedded Web now signs in each browser separately, so a team can share one Web server: everyone sees only their own conversations, approvals and permission mode, and picks from the models their admins configured. File and shell tools are off on hosted servers by default. Load-tested with 1,000 people on one 4-core server ([docs/web-sizing.md](docs/web-sizing.md)). Web in front of Sovrant.Server (remote mode) is still single-user — Phase 146.

### Added

- **Long conversations fit the model (Phase 148).** Older messages are now summarised when a request reaches **75% of the model's context window** (was a fixed 80,000 tokens for every model — too early on large models, never on small ones). `SOVRANT_COMPACT_THRESHOLD` wins when `SOVRANT_ENV_OVERRIDE` is on; otherwise the configured threshold is used only when a model's window is unknown; 0 still turns it off. It is checked before each request as well as after each reply. The newest messages stay word for word (by size, not "last 4"), a tool call is never separated from its result (an orphaned result was rejected by providers), and the first request, the request being worked on, an approved plan and the latest tool error are kept word for word in the summary. The summary is saved with the conversation, so reopening it sends the summary instead of the full history again. Chats show "Earlier messages were summarised to fit the model's context window" on that reply (Web and Desktop); the full messages stay on screen and in exports. The summary still uses the conversation's own model.
- **A default set of MCP servers for personal workspaces** (Phase 148). Workspaces → Personal workspaces has an **Integrations (MCP servers)** section beside the models: everyone gets those servers in their personal workspace, plus any enabled just for them under Manage (additive, unlike the model default set). Adding a server on Integrations offers the team workspaces plus one **"Personal workspaces (default set)"** option, unticked — no longer one checkbox per person. Web and Desktop.
- **Long-running work (Phase 145, A8).**
  - **Run time limit:** any run — a chat reply, a workflow run, a swarm, a scheduled job — stops after **2 hours** by default, keeping what it finished, and says so ("Stopped after 2 hours — the time limit set by your admin"). Admins change it under Users → Registration & sign-in → **Stop runs after** (15 minutes to 8 hours; `SOVRANT_MAX_RUN_MINUTES` is the starting value). Workflows stopped this way are marked failed with the reason instead of looking as if they were still running.
  - **Work outlives signing out:** signing out or timing out doesn't stop your work; it runs as you and the result is in the conversation when you're back.
  - **Approvals wait for you:** a run that needs an approval while none of your tabs is open now waits — until you answer, the run is stopped, or the time limit — instead of being refused at once. A banner ("A run is waiting for your approval") links to it from any page, the card appears when you open that conversation, and a request on a tab you close moves to your next tab. Waiting doesn't use up a reply's own 5-minute timeout; it counts toward the run limit.
  - **Security sign-outs stop work:** "Sign out everywhere", an admin revoke and disabling an account stop that person's running replies, workflows and swarms.
- **Admins set how long people stay signed in to Web (Phase 145, A7).** Users → **Registration & sign-in** (Web; Desktop under the registration switches) has a Sign-in section: allow "Keep me signed in" or not, how long it lasts (7, 14, 30 or 90 days), sign out after inactivity (15 minutes to 8 hours) and at most (8, 12 or 24 hours). Changes reach browsers already signed in within about a minute: shorter limits shorten existing sign-ins, turning "Keep me signed in" off makes remembered browsers follow the inactivity and maximum limits, and longer limits never extend a sign-in that already exists. The Sign in page's wording follows the settings, and the checkbox is hidden when it's off. The `SOVRANT_WEB_*` variables are now only starting values. **"Keep me signed in" now lasts 14 days by default (was 30).**
- **Web load test and sizing guide (Phase 145, part E).** `tools/Sovrant.LoadTest` starts a real Web server, signs people in through the real form, opens a real Blazor connection for each and clicks between pages, measuring memory after a full garbage collection. Results: 1,000 people on one 4-core laptop within a 2 GB memory limit — no errors, page changes 33 ms (p95), about 0.5–1 MB per connected person. [docs/web-sizing.md](docs/web-sizing.md) gives server sizes by team size and how to set a memory limit.
- **Web: each browser signs in separately (Phase 145, part A).** Sign-in sets an HttpOnly cookie for that browser, so two people on one Web server are two different users, each with their own workspace, model, conversations and Home. Signed out after **1 hour** without activity (renewed by activity) and after **12 hours** regardless; **"Keep me signed in on this browser for 30 days"** on the sign-in page. All three are env-settable: `SOVRANT_WEB_IDLE_MINUTES`, `SOVRANT_WEB_MAX_SESSION_HOURS`, `SOVRANT_WEB_REMEMBER_DAYS` (`0` hides the checkbox). Sign out (this browser) and Sign out of all browsers are on Settings. If you're signed out by the timeout or by an admin, the sign-in page says why. Remote mode (Web in front of Server) still uses one sign-in until part C.
- **Web: tool approvals and permission mode are per person (Phase 145, part A).** An approval prompt goes only to the person whose work asked for it — the tab showing that conversation, else another of their tabs — and is never shown to anyone else (no tab open: denied, as before). Your permission mode (Settings) is saved for you and applies to your conversations only; Plan mode entered in one chat no longer switches everyone's.
- **Web: the sign-in timeout works inside an open tab, plus an account menu and admin control of sign-ins (Phase 145, part A).** Typing or clicking renews your sign-in (a light ping at most once a minute); an open tab checks every minute and goes to Sign in, saying why, when its sign-in ends (an hour idle, the 12-hour limit, revoked, or signed out in another tab), and the server stops acting as you even if the page ignores that. The avatar at the bottom of the sidebar opens your account menu: how long this browser stays signed in, how many browsers you're on, Settings, Sign out, and Sign out of all browsers. **Admin → Users** shows where each person is signed in, with **Revoke** per browser and **Sign out everywhere**, on Web and Desktop.
- **Web: each member's model choice is their own (Phase 145, part B).** Members pick from the admin-configured models allowed on the workspace they're in, and that pick applies to their conversations only. Before, a pick in the top bar rewrote the server's global model, provider and default key, so one person switching changed everyone's model mid-conversation. Signing in no longer copies anyone's choices into the global configuration. If a member's pick isn't allowed on the current workspace, their conversations use the workspace default.
- **Admins: a default model set for personal workspaces.** Admin → Workspaces → **All personal workspaces** chooses which configured providers (and their models) every personal workspace gets, plus a default model, on Web and Desktop. It's one setting, editable any time: added models appear in everyone's picker; anyone using a removed model moves to the default on their next message. Team workspaces keep their own list. Until an admin saves a default set, personal workspaces keep their current list.
- **Members can use the providers an admin configured.** Providers added under Admin → Providers and enabled for a workspace now reach that workspace's members; before, they only appeared for the admin who created them.

> **Migration note:** **V049 (additive):** new `web_sign_ins` table, one row per browser sign-in (only a hash of the cookie token is stored). Existing data is untouched. SQLite only for now: under the Postgres backend, users and sign-ins stay on SQLite (Phase 134 Part B).

### Security

- **WebFetch could reach the server's own network.** Only URLs that spelled out a private IP were refused, so a hostname resolving to one (an internal service name, `localhost.`), or a public page redirecting to the cloud metadata address (`169.254.169.254`) or an internal service, got through. Every connection is now checked on the address actually connected to — covering hostnames, each redirect and DNS rebinding — against loopback, private, link-local, carrier-grade NAT, multicast and reserved ranges (IPv4 written as IPv6 included). Connections through a configured web proxy are allowed. Applies everywhere WebFetch runs, as the old check did.
- **Members could run commands on Server through evals.** `POST /v1/evals/run` was open to any signed-in user, and eval code graders run commands from suite files on the server. It's now admin-only.
- **Web: members could run slash commands that affect everyone or the server's files.** `/eval`, `/memory` (edits the server's memory files), `/artifacts` (could export a zip to any path on the server, replacing what was there), `/swarm` (could switch swarm on for everyone with "yolo" permissions), `/websearch` and `/provider` (change the search backend or pinned provider for everyone) are now admin-only in Web chat. Desktop and the CLI are unchanged.
- **Web: no automatic sign-in after a restart.** Web saved the last sign-in token and restored it at startup for the whole server, so after a restart any visitor was signed in as that user without a password. Web no longer saves the token, deletes one left by an older version, and everyone signs in again after a restart. A guard test keeps it that way.
- **Web and Server: file and shell tools are off for everyone by default — admins included (Phase 145 Part D). Breaking for Server/API users who relied on them.** These tools run on the server itself, as its account with no folder limits, so an agent could reach other people's files, the database or the server's settings; hosted services don't run them on their own servers. Two Governance switches (Web and Desktop): **Allow file and shell tools on this server** (`SOVRANT_GOVERNANCE_HOST_FILE_TOOLS`), and, when that's on, **Let members use file and shell tools** (`SOVRANT_GOVERNANCE_MEMBER_FILE_TOOLS`); without the second only admins can use them. Covers files (Read, Write, Edit, Glob, Grep, …), shell (Bash, PowerShell, REPL), **background tasks (`TaskCreate`, which runs a shell command and was missed before)**, worktrees, LSP and code tools. Blocked tools are now also **hidden from the model**, and the system prompt tells it to save files with the Artifact tool; it no longer includes the server's own `memory.md` files and git status, which belonged to whoever runs the server. On Server the check uses each request's real user; scheduled workflows run as their owner. Desktop and the CLI run on your own machine and are unaffected. Safe code execution for hosted users is planned as Phase 147 (sandboxes).

### Fixed

- **The model wasn't told which shell runs its commands.** Phase 43's hint (on Windows: write PowerShell — `;` not `&&`, PowerShell commands) lived in `SystemPromptBuilder`, which nothing used, so it never reached the model and Windows runs could get bash one-liners that fail. It's now part of the real system prompt whenever shell tools are available; the unused class is removed.
- **Personal workspaces flooded Admin → Workspaces and Add provider.** Every member's personal workspace appeared as another "Personal" row and another provider checkbox, though personal workspaces get their models from the default set. Workspaces now lists team workspaces plus one **"Personal workspaces — N people"** entry with a grid by person (email, role, created, Manage); Add provider offers the team workspaces plus one **"Personal workspaces (default set)"** option, **unticked by default** — it no longer pre-ticks the admin's own personal workspace. Web and Desktop.
- **Admin settings were silently ignored when an environment variable was set.** For 28 settings — governance (level, audit log, blocked commands, protected files, secret patterns, the file and shell tool switches), trust boundary, and runtime tuning — a set `SOVRANT_*` variable always beat the app, so changing the setting in the app did nothing. They now follow the same rule as provider keys, with **one switch, `SOVRANT_ENV_OVERRIDE`** (`SOVRANT_ENV_KEYS_OVERRIDE` still accepted): by default env values **seed** the app once and the app's values win after that; with the override on, env values are final and the app shows those settings — and provider keys from the environment — **disabled with a note** naming the variable, and refuses to save them. Covers Governance, Trust Boundary, Users → Registration & sign-in (including the new sign-in and run-limit settings) and Desktop's API key field. **Upgrading:** a variable you set before now seeds the app on the next start; if it must stay in force, set `SOVRANT_ENV_OVERRIDE=true`.
- **Cancelling a workflow didn't stop it.** Cancel (Workflows page on Web and Desktop, the API, `/workflow cancel`) only changed the status: the run carried on, kept using the model, and then wrote its own status over the cancel — so a cancelled workflow could show "running" again, or finish anyway. Cancel now stops the run, and a cancelled workflow can't be changed back by a run that's still finishing (including one in another app). Shutting down still leaves running workflows to resume after a restart.
- **Web: a page load could fail now and then on a busy server.** The new waiting-approvals banner looked up a service while the page was being torn down after prerendering, when the request's services were already gone; the error aborted the response. It now looks the service up once when the layout starts.
- **A cancelled agent task could be reported as "timed out".** When the caller cancelled and the coordinator's own timeout had also fired by the time the cancellation was handled (a busy server), the caller's cancellation now wins — it happened first.
- **Web: a dark box around the page heading after a refresh.** The heading is focused on load so screen readers announce the page; the browser drew its focus outline around it. The outline is now hidden for headings (they aren't controls), and the focus move stays.
- **Work outside a chat ran on the install default model.** Workflow runs (Workflows page, API, scheduler), webhooks and swarms started through the API now use their owner's model pick from the models allowed in their workspace — the same choice as their chats. A workflow started from a chat keeps that conversation's model.
- **Admin Home said "Invite your team" even after people had joined.** The step only counted members of team workspaces, but people join by registering into their own personal workspace, and Web has no invites yet. It's now "Add your team" (open registration, then set roles) and ticks once anyone else has an account.
- **Web: a new workspace didn't appear in the top bar until you signed in again.** Creating or deleting a workspace under Admin → Workspaces didn't tell the top bar. It does now, and the top bar also rechecks your workspaces on every page change — so one someone else adds you to shows up too. If the workspace you're in is deleted, you're moved back to your personal workspace.
- **Web: dropdown lists looked broken in the dark theme.** The page never told the browser it was dark, so open lists were drawn in the browser's light style with light text. Native controls now follow the theme, and option lists use the theme's colours.
- **Everyone was labelled "owner" in the bottom left.** It showed the role in the current workspace, and everyone owns their own personal workspace. It now shows the account role — **Admin** or **Member** — on Web and Desktop.
- **Server: admin-only routes answered members with a 500 instead of a 403.** Auth settings, config, engine and eval routes used a response that needs an authentication service Server doesn't have; members were still refused, but with "Internal Server Error". They now get 403 Forbidden.
- **A sign-in rush could use gigabytes of memory.** Each password check uses Argon2id with 64 MB, and 20 people signing in at once needed 64 MB each at the same time (a 300-person test peaked at 3 GB). At most one check per CPU core (up to 8) now runs at once; the rest wait their turn. Password strength is unchanged.
- **Leaving a running chat and coming back broke the reply.** Three causes, on Web and Desktop:
  - **Long replies lost their middle:** the buffer that rebuilds a reply you navigated away from stopped at 500 events, and a long reply streams thousands of text pieces. Text pieces are now merged, so the whole reply comes back.
  - **Web:** the rest of the reply was attached to your *previous* answer instead of its own message.
  - **Web:** opening a conversation whose reply had already finished (still ticked in the Active list) showed the reply twice — it was loaded from the conversation and replayed on top. Only a reply that's still running is replayed now.
  - **Desktop:** coming back through the sidebar added the start of the reply a second time; coming back from Home or Command Center opened the conversation without the running reply. All paths now pick up the running chat where it is.
- **Old, unanswered requests could be carried out later.** When a turn failed (no reply), the message stayed in what the model was sent, so a later unrelated message could set it off. Reported: a conversation held six unanswered "make a pdf on using ai at non profits" messages from a failed turn weeks earlier; replying "are you here" made the model generate that PDF. Messages that never got a reply (and any half-finished tool step from that turn) are no longer sent to the model, on Web, Desktop, Server and the CLI. They stay in the conversation, so you can resend one deliberately.
- **A conversation's own model was ignored:** the conversation runtime always used the server-wide model, so Sovrant.Server's per-session model (`model` on a chat request, or set on a session) was saved but never used. It's used now.
- **Postgres: new conversations were public:** the Postgres store didn't set `is_private` when it created a conversation, so the column default (0, public) applied. New conversations are now private, as on SQLite. Conversations created on Postgres before this fix keep their current setting; owners can make any of them Private from the chat header.
- **SQLite → Postgres migration made every conversation public:** the migrator didn't copy `is_private`. It does now.
- **Postgres: private conversations were shown to admins, and the privacy toggle failed.** Postgres conversation lists never read `is_private` or `workspace_id`, so every conversation looked public: admins saw private titles in Command Center instead of "(private)", and shared conversations never reached teammates' Home → Activity. Reading a conversation's privacy threw (an integer cast to a boolean) and setting it failed (a boolean written to an integer column). All fixed; lists now return the same fields as on SQLite, and a Postgres test covers it (runs when `SOVRANT_TEST_PG` is set; not yet run against a live database, tracked in Phase 134).
- **Home said conversations were public by default:** the member "Privacy & governance" card now says "Your conversations are private by default. Make one Public to share it with your workspace." A test checks the copy against the real default.
- **Web chat privacy tooltip:** "Public" now says it's visible to your workspace and admins (it said admins only).
- **Desktop chat text overflow (long-open known issue):** no longer reproduces since the Phase 137 chat rebuild. Long URLs, long link text, unbroken words, long inline code and wide table cells all wrap inside the reply; code blocks scroll sideways in their own box. A headless test now guards it.

### Internal

- **Server's `dotnet run` profile matches its real port** (Phase 148): it said `5091` (and an unused `https` profile `7275`) while Server listens on `SOVRANT_PORT`, default `5200` — `dotnet run` warned about overriding the address and opened a browser on the wrong port. The profile now uses `5200` and doesn't open a browser (it's an API).
- **Flaky tests fixed** (Phase 148): test cleanup in 51 classes no longer fails when Windows still holds a temporary database file (SQLite pool, indexer, antivirus) — the cause of `GroupMailboxTests`' intermittent failures; `McpToolRegistrarRetryTests` waits for the settled retry state instead of a fixed pause or an instant check, and allows a busy run up to 15 s. `OrchestrationCoordinatorTests` use agents that never finish on their own and a coordinator whose timeout can't fire during a stalled run (timer callbacks can queue for seconds on a busy machine), and the Server test host no longer runs the background workflow scheduler (its ticks could change a workflow mid-test). Repeated full-suite runs also caught the Web page-load bug above.
- **No personal data in the repository** (Phase 148): the maintainer's name and email in avatar tests, a code comment, both design mocks and doc examples are replaced with a neutral example person (Alex Morgan, alex.morgan@example.com). The JS SDK's repository link and the model-metadata request header now point at `github.com/ramseur/sovrant` instead of the old `sovrant-engine` name.
- **`Sovrant.Ui.Tests` sometimes hung forever.** The headless Avalonia render tests share one UI thread and occasionally deadlocked when run in parallel (3 of 15 runs). The project now runs its tests one at a time (a few seconds in total); 20 of 20 runs clean.
- `ConcurrentUsersTests`: 50 people take turns at the same moment on one runtime; each request keeps that person's model, identity, conversation and tool list, and members never get an admin's file tools.
- New `Sovrant.Web.Tests` project: multi-user tests that run the real Web app in-process on a throwaway database (one cookie jar per simulated browser).
- **Desktop:** all 72 `TextBox.Watermark` uses renamed to `PlaceholderText` (Avalonia 12 marks `Watermark` obsolete). The Desktop build is free of AVLN5001 warnings.
- **New `Sovrant.Hosting` project:** ASP.NET Core hosting helpers shared by Web and Server only, so Desktop and the CLI don't pull in ASP.NET Core. `ForwardedHeadersSetup` now lives there once instead of being copied into both apps.

---

## [2.0.0] — 2026-10-06

**A major release:** the app (`Directory.Build.props`) and the JS SDK (`@sovrant/sdk`) both move to **2.0.0**, because the Missions → Workflows rename removes the `/v1/missions*` API and the SDK's mission methods (see Breaking changes).

Workflows that plan before they run (and run on their own on Sovrant.Server), a new **Home** page with first-run onboarding, conversation folders, a refreshed app shell (sidebar, chat, icons) on Web and Desktop, friendly MCP connection errors, Ollama only when you've actually set it up, environment configuration that works in containers, and an API and SDK that can do what the apps do.

> **Migration notes:**
> - **V047 (one-way rename):** renames `missions`→`workflows`, `mission_events`→`workflow_events` and `mission_scratchpad`→`workflow_scratchpad` (plus their indexes and the `mission_id`→`workflow_id` FK column) via `ALTER TABLE … RENAME`. No data loss: existing rows and their full event journals carry over. There is no realistic undo once written under the new names, so it was tested against a copy of a real dev database. `db/postgres/PostgresSchema.sql` and `db/supabase/migrations/` carry the equivalent guarded rename (idempotent, safe to re-run).
> - **V048 (additive):** new `session_folders` table, and new nullable `sessions.folder_id` and `agent_runs.session_id` columns. Existing rows are untouched (both columns start `NULL`). Verified against a snapshot of a real database. Postgres: `PostgresSchema.sql`; Supabase: `db/supabase/migrations/20261002000000_session_folders.sql`.
> - No other schema changes. Onboarding state (`onboarding.*`) uses existing user preferences.

### Breaking changes

- **Missions are now Workflows, with no alias period:**
  - **HTTP:** `/v1/missions*` → `/v1/workflows*`.
  - **SDK** (`sdk/js`): `createMission`, `listMissions`, … → `createWorkflow`, `listWorkflows`, ….
  - **CLI:** `/mission` → `/workflow`.
  - **Agent tool:** `Mission` → `Workflow`. Built-in governance tiers were updated in lockstep; custom governance rules that name the `Mission` tool need updating.
  - **Cockpit rows:** `Kind: "mission"` → `"workflow"`.
  - **IDs:** new workflow IDs start with `workflow-`; existing `mission-` IDs keep working (IDs are opaque).
- **Ollama is no longer always registered.** Sovrant only contacts Ollama when an admin has added an Ollama provider **and** enabled it for the workspace. Installs that relied on the implicit `localhost:11434` provider need to add it under Admin → Providers. `OLLAMA_BASE_URL` now only pre-fills that provider's address.
- **`GET /v1/sessions` no longer lists system sessions** (it gained fields; see Changed).

### Added

- **Workflows (Phase 129):** give Sovrant a goal; it plans the steps and works through them.
  - **Background scheduler (Sovrant.Server):** `WorkflowSchedulerService` advances Planning/Running workflows with bounded concurrency. Configure it with `SOVRANT_WORKFLOW_POLL_SECONDS` / `SOVRANT_WORKFLOW_MAX_CONCURRENT` or workspace settings. Web and Desktop in embedded mode don't run the scheduler: a workflow advances when you press Run now / Resume or ask the Workflow tool.
  - **Workflows page (Web + Desktop):** goal, status, plan steps, event journal, and Run now / Resume / Cancel / Export. Plan and Journal are separate tabs, and the page refreshes live (every 4 s) while a workflow is planning or running.
  - **Plan first, then run:** "Generate Plan first" has the selected model break the goal into steps, which you can review and edit (add, remove, rewrite, change tier) before running. An edited plan is no longer silently re-planned.
  - **Real output:** the journal shows each step's actual output and artifact count, not just "Completed".
  - **A linked chat for every workflow:** seeded with the goal at creation. When a workflow completes, fails or needs review, a status message is posted there, however it was advanced (you, the scheduler, or the Workflow tool).
- **Home and first-run onboarding (Phases 140–142):** the Dashboard is now **Home**, on Web and Desktop.
  - **Overview tab (opens first):**
    - **Greeting:** "Welcome to Sovrant, <name>" on your first visit, then "Welcome back, <name>".
    - **At a glance:** a row of your six stats; each opens Activity.
    - **Get started checklist:** numbered steps across the page, ticked from real state. It collapses to "All set" with Dismiss when finished. Admins see "Set up Sovrant for your team" (connect a provider, enable providers for a workspace, invite your team, connect an integration, create an agent); members see "Get started" with only things they can do themselves (pick a model, first conversation, try an agent, explore Knowledge).
    - **What Sovrant can do:** eight cards linking to each area. Integrations, Trust Boundary & Governance and Workspaces are described to members as "Managed by your admin", with no link.
  - **Activity tab:** the stats and activity table.
  - **First-run sign-up:** on a server with no accounts, the login screen explains that the first account becomes the administrator and offers "Create administrator account" (Enter submits). It also shows an approval note when new accounts need approval, a progress line while working, and success messages in the success style. Based on Rahul Singh's issue #27.
  - **Starts on Home:** every launch and sign-in, including after first-run provider setup. `/welcome` redirects to Home; the nav item says Home (the URL is still `/dashboard`).
  - **Bigger chat welcome:** the empty chat fills the main area, with a larger mark and title, a 3-column suggestion grid, and a "What Sovrant can do" strip linking to Home. Based on Rahul Singh's #28.
- **Conversation folders (Phase 133):** file any conversation into a per-user folder tree, up to 5 levels deep and across all workspaces, on Web and Desktop.
  - **Managing folders:** ⋯ menus (new subfolder, rename, move, delete), a Move dialog, a chat-header breadcrumb with Move, search across folders, and drag and drop that refuses invalid drops while you drag. Deleting a folder moves its contents up a level; no conversation is ever deleted.
  - **Sidebar labels** (`Agent · x`, `Workflow · Running`, `Swarm · n runs`, `Team · n runs`, `Webhook · source`) are derived from live links, never stored.
  - **API and SDK:** 5 endpoints (`/v1/session-folders`, `PUT /v1/sessions/{id}/folder`) and SDK methods (`listSessionFolders`, `createSessionFolder`, `updateSessionFolder`, `deleteSessionFolder`, `moveSessionToFolder`).
  - **Every run gets a conversation:** swarm and team runs launched from a chat record it (`agent_runs.session_id`), and runs started elsewhere get their own, so every run can be found and filed. `POST /v1/swarm` now also records an `agent_runs` row.
- **Friendly MCP connection errors (Phase 139):** when an MCP server can't connect, Sovrant says why in one sentence instead of printing stack traces.
  - **Failure kinds:** couldn't resolve the host, not responding (timeout or refused), rejected credentials (401/403), or a certificate problem.
  - **Integrations (Web + Desktop):** an **Unavailable** badge, the reason, what happens next, and **Retry now**, or **Update key** for rejected credentials.
  - **Top bar:** the Integrations menu shows a warning with the reason on hover.
  - **Automatic retries:** network failures retry in the background after 10 s, 1 min and 5 min, so a server that was down at startup comes back, tools included, without a restart. Credential errors aren't retried.
  - **Console:** one line per failure. The full detail is in the log file.

- **API & SDK parity for 2.0 (Phase 143):** the API and JS SDK can now do what the apps do.
  - **Workflows:** `POST /v1/workflows/plan` (plan for review without running), `PUT /v1/workflows/{id}/plan` (edit the steps) and `POST /v1/workflows/{id}/cancel`.
  - **MCP status:** `GET /v1/mcp/servers` reports each server's state, a friendly reason and the next automatic retry; `POST /v1/mcp/servers/{name}/retry` (admin).
  - **SDK (`@sovrant/sdk` 2.0.0):** `planWorkflow`, `saveWorkflowPlan`, `cancelWorkflow`, `setWorkflowPrivacy`, `setSessionPrivacy`, `setAgentRunPrivacy` and `retryMcpServer`. `Workflow.status` now includes `awaitingHuman` and `cancelled`, and `Workflow` carries `plan_json`, `is_private` and `completed_at`.
- **Environment configuration that works everywhere (Phase 144; GitHub #33, #34, #35):**
  - **Provider keys from the environment:** `LLM_API_KEY` (alias `OPENAI_API_KEY`), `PROVIDER_API_KEY`, `OPENROUTER_API_KEY`, `BRAVE_API_KEY` and `FIRECRAWL_API_KEY` are imported into the encrypted credential store on first boot. After that the stored value wins, so changes made in the UI stick. `SOVRANT_ENV_KEYS_OVERRIDE=true` re-imports them on every start.
  - **No setup for containers:** with `LLM_API_KEY` set, it becomes one shared provider (owned by the first admin) in the default model set for everyone's personal workspace. `LLM_BASE_URL` sets its address (otherwise inferred from the key) and `SOVRANT_MODEL` the default model.
  - **Web hosting:** `SOVRANT_WEB_PORT` (default 5100); `GET /health` and `GET /ready` (503 until start-up finishes) for container probes.
  - **Reverse proxies (Web and Server):** `X-Forwarded-For/-Proto/-Host` are honoured from trusted proxies: loopback by default, plus `SOVRANT_TRUSTED_PROXIES` (IPs, CIDRs or `*`).

### Changed

- **App sidebar (Phase 135):** Conversations, with their folders, stay in the sidebar on every page.
  - **Nav groups:** Knowledge, Agents and Admin are collapsible groups with their pages inline. One group is open at a time, and the current page's group opens automatically.
  - **Collapsed rail:** opens a flyout of a group's pages on hover, click or Enter/Space. Chat's flyout lists the 5 most recent conversations.
  - **Restyle:** the left nav has line icons, an accent bar for the active item, and Admin's pages grouped under Overview / Access / Safety / System. The old per-group side panels are gone.
  - **Brand mark:** shown only in the browser tab (Web) and title bar (Desktop). The rail's brand row is gone, and the collapse toggle sits on the rail's edge.
- **Chat (Phase 137):** user messages are right-aligned bubbles with an initials avatar; assistant replies sit flat beside a neutral avatar, with one model · elapsed · Copy line.
  - **Layout:** the thread and composer share a centred column, capped at 760px.
  - **Send/Stop:** one brand icon button is Send, and becomes Stop while a reply is generating. Esc stops a reply on Web too.
- **Icons (Phase 136):** Web and Desktop share one Lucide icon vocabulary (`Sovrant.Api.Ui.IconNames`). Every emoji and hand-copied icon in the UI chrome is gone. Brands use a category icon until licensed logos are added. `IntegrationCatalog.Icon` now holds an icon name instead of an emoji.
- **Model providers (Phase 138):**
  - **Own address:** every provider profile, cloud or local, uses its own URL. LM Studio and other local endpoints are no longer sent to Ollama's port.
  - **Workspace enablement:** a saved provider that isn't enabled for the current workspace is switched off, with a clear message, until it is.
  - **Local providers:** first-run setup accepts an empty API key for Ollama and LM Studio.
- **Orchestration:** the Swarm-defaults gear is now an explicit Team / Defaults toggle.
- **Web favicon:** Web now has a favicon, the same mark as Desktop.
- **`GET /v1/sessions` returns more per row:** `session_id`, `title`, `updated_at`, `folder_id`, `agent_name`, `is_private` and `labels`, alongside `id`.
- **Faster Web sidebar:** it uses stored titles instead of loading every conversation's history.
- **Desktop picks up changes made on Web** (same database): the conversation tree reloads when the Chat menu opens or the window regains focus.

### Fixed

- **Documented environment variables that did nothing:** `LLM_API_KEY`, `SOVRANT_MODEL`, `LLM_BASE_URL`, `OPENROUTER_API_KEY` and others were listed in `.env.example` but never read. All of them work now (Phase 144), and a test fails if `.env.example` documents a variable the code doesn't read.
- **`.env` was loaded too late for some variables:** `SOVRANT_USER_ID` (Web, Desktop) and `SOVRANT_RUNTIME_MODE` (Web) were read before `.env` loaded. Every app now loads `.env` first.
- **SDK `createWorkflow` ignored `session_id`, `workspace_id` and `project_id`:** the route didn't bind snake_case fields. It does now, like the other routes.
- **Prompts sometimes needed sending twice:** OpenRouter (especially `:free` models) can answer HTTP 200 and then report a rate limit or busy upstream *inside* the stream, or close it empty. The turn "completed" in about 0.3 s with no reply.
  - **In-stream errors:** now surfaced as provider errors.
  - **Empty replies:** count as failures.
  - **Retries:** both are retried by the existing 3-attempt backoff, and only shown in chat with Retry if every attempt fails.
- **Desktop crashed when you closed the sign-in window or the setup wizard:** a shutdown loop ended in a stack overflow. Quitting now goes through one exit routine that runs once, with a watchdog so a stalled exit can't leave a process running.
- **Desktop: "+ New" on the Agents page did nothing:** the editor was hidden along with the cleared selection.
- **Desktop opened the Agents page after signing out and back in:** it now starts on Home.
- **Desktop: admin pages could be opened by name:** in-app links naming an admin page opened it for non-admins, although the nav group was hidden. Desktop now refuses them, matching Web.
- **Web: importing several MCP servers at once connected only the first:** the page updated from the wrong thread and the error was swallowed. The same mistake in the OAuth connect flow is fixed too.
- **Workflows:**
  - **Double runs:** clicking Run twice could start two full plan-and-execute cycles at once.
  - **Leftover "mission" wording:** removed from Dashboard and journal labels.
  - **Long titles:** long workflow and team titles now wrap instead of overflowing.
- **Swarm file locks never applied to `Write`/`Edit`:** concurrent swarm workers could overwrite each other's files. Locks now apply under the real tool names, and `SwarmConfig.FileLocksEnabled` is honoured.
- **13 built-in tools had no explicit governance tier:** they fell back to the default. Read-only tools are now Safe; artifact-writing ones are Moderate. A coverage test catches missing tiers.
- **Isolated agents failed when the child process exited early:** a broken pipe on closing stdin failed the run. (From Rahul Singh's fork, PR #8.)
- **Eval code graders ran only the first word of their command on Linux/macOS.**
- **Artifact file URIs on Linux/macOS** were malformed (`file:////home/...`).
- **Remote mode:** the session list read the wrong field and threw.
- **Postgres:** session search failed (column mismatch).
- **Desktop Orchestration buttons rendered transparent:** a brush lookup missed application resources.
- **Desktop sign-in window ignored the theme:** its background pointed at a resource that didn't exist, and error text was hard-coded red. Both now use theme colours.
- **Gemma 4 capability overrides had expired** (2026-07-01) and were being ignored; renewed.

### Internal

- New `Sovrant.Ui.Tests` project (xUnit v3 + Avalonia headless): icon vocabulary, no-emoji guard, headless render tests, and Desktop Home / Welcome / Integrations render tests.
- Tests that change process environment variables now run in one non-parallel collection (fixes an intermittent `OllamaOptInTests` failure). The LSP Windows-path test is skipped on non-Windows hosts.
- `docs/design/` (`web.html`, `desktop.html`, `README.md`) is the cross-platform design record; every UI phase is mocked there first.
- Test suite: 2,474 tests (3 skipped on Windows).

---

## [1.5.0] — 2026-08-26

> **Migration note:** V044–V046 are additive only (skill description/agent enrichment, code-manifest scaffolding, CodeValidateTool guide seed). No destructive schema changes in this release.

### Added

- **Phase 128 — code generation quality gates (Parts A–D)**: artifact routes gain proper content-disposition + security headers on zip download and force-download for unsafe-inline file types; `ArtifactManifest` gains a `Code` manifest (template, language, kind, build/run/test commands, entry point) populated for all 21 scaffold templates; every scaffold gets a CI workflow (`.github/workflows/ci.yml`) plus per-language project scaffolding (`.sln`/`Directory.Build.props`/`.editorconfig` for .NET); `CodeCreateTool`/`CodeCreateMultiTool` return build/run/test/next-step guidance in their responses (V045).
- **Phase 128e — `CodeValidateTool`**: compiler-free structural quality gates for generated code scaffolds — critical/warning gate checks per language (`.sln`, `package.json`, `go.mod`, `Cargo.toml`, `pom.xml`, etc.) plus universal gates (README, `.gitignore`, CI workflow), with remediation guidance per failed gate (V046).
- **Phase 114 — enriched all 32 built-in skill descriptions**: every BuiltIn skill row gets a 2–3 sentence description for the `IKnowledgeRouter` harness and Skills page; 9 skills with unset agent delegations get one wired; `verification-loop` skill's reference to a non-existent `Verify` tool corrected (V044).
- **Phase 126 — chat conversation UX**: per-turn tool calls collapse into a single work strip ("N actions · Read x3 · Grep x2 · 2.4s") with two-level expand, replacing the old per-tool-call box stack, on both Web and Desktop. Answer renders above the (now subordinate) work strip. Light-theme status colors (`--status-pass/warn/fail`) now defined explicitly instead of inheriting dark-theme values.
- **Standalone Postgres/Supabase database layout**: `db/postgres/PostgresSchema.sql` (plain Postgres, no Supabase-specific triggers/RLS) and `db/supabase/migrations/` (full GoTrue-mirrored schema for the Supabase CLI) replace the single combined schema file.

### Changed

- **Artifacts are projects-only** — workspace-level (project-less) artifact storage removed; every artifact now nests under `{workspace}/projects/{project}/artifacts/{run}`. On-disk root corrected to `~/.sovrant/workspaces` (previously `~/.sovrant/artifacts`, inconsistent with existing docs).
- **Provider setup pre-selects the personal workspace** by default when adding a provider (Web + Desktop) — other workspaces remain opt-in.
- **API key is now optional for local providers** (Ollama, LM Studio) on the provider add form, with UI copy reflecting it; previously required a dummy key.

### Fixed

- **Provider pin was abandoned on failure, silently rerouting to unconfigured Ollama** — `SmartRouter` dropped an explicit provider pin the moment the pinned provider was marked unhealthy (e.g. after repeated 401s from an expired key), falling back to cost-scored selection across *every* registered provider. Ollama is always registered at cost `0.0` regardless of whether it's configured, so it won every such fallback and failed against an unreachable `localhost:11434`. A pin now always wins, healthy or not.
- **Tool registry sent unbounded to OpenAI-compatible providers** — `ModelCapabilities.MaxTools` was never populated for any model, so the existing per-model tool cap never engaged; a full registry of 140+ tools (built-in + enabled MCP servers) got sent as-is and was hard-rejected by OpenAI/OpenRouter/Ollama's shared 128-tool limit. Added a 128-tool fallback cap for any model without an explicit override.
- **Model list not loading for Ollama** (Web + Desktop) — model-fetch helpers always set an `Authorization: Bearer` header, sending a malformed one when the key was empty; Ollama rejected it and returned no models.
- **Model list not loading when switching providers on Settings page** — the API key field was cleared before the model fetch fired, so key-gated providers (OpenRouter, etc.) always queried with an empty key.
- **Artifact routes missing workspace-membership authorization** — the two artifact-serving HTTP routes had no authorization check; any authenticated user could fetch any workspace's artifacts by guessing the URL. Both now 403 non-members, matching the existing `/v1/artifacts` API rule.
- **Provider setup "Set up →" link routed to a dead URL** — pointed at `/settings?tab=providers`, which Settings.razor silently ignores; now routes to `/admin/providers?provider=X` and preselects the provider.
- **`PostgresSchema.sql` out of sync with V043** — the username-column drop and unique constraint removal from the SQLite migration weren't mirrored to the Postgres/Supabase schema.

---

## [1.4.0] — 2026-06-25

> **Migration note:** V043 rewrites all `usr_{hex}` primary keys to email addresses and drops the `username` column via table recreation. Back up your database before upgrading any instance with existing users. The `POST /v1/users` request body and `GET /v1/users` response shape have changed (see **Changed** below).

### Added

- **V043 migration: email as user_id** — replaces opaque `usr_{hex}` PKs with the user's email address across all FK and soft-reference columns (`workspace_members`, `project_members`, `api_tokens`, `user_roles`, `auth_credentials`, `sessions`, `agent_runs`, `user_preferences`, `provider_profiles`, `swarm_events`, `workspace_memory`, `workspace_settings`, and more). Personal workspace IDs are updated in tandem (`ws-personal-usr_abc` → `ws-personal-john-example.com`). The `username` column is dropped from the `users` table (table recreation required due to SQLite UNIQUE column drop restriction).
- **MigrationRunner `-- sovrant:no-fk` directive** — migration SQL files that begin with `-- sovrant:no-fk` have `PRAGMA foreign_keys = OFF/ON` applied outside the transaction, enabling PK cascade rewrites that SQLite otherwise prohibits inside transactions.

### Changed

- **`IUserService.CreateAsync` signature** — removed `username` parameter; auth-registered users now use their email as `user_id` directly. OS-seeded dev identities use the explicit `userId` override.
- **`User` and `UserProfile` records** — `Username` property removed; display patterns now use `email ?? userId`.
- **`IUserService` — `GetByUsernameAsync` removed**, `UpdateAsync` no longer accepts `username`.
- **`POST /v1/users` admin route** — `username` field removed from request body; `email` is now required.

### Fixed

- **Provider label showed "Local" instead of "Ollama/OpenRouter"** — `FriendlyProviderName` now checks `provider.Name` before falling back to host-URL matching; `SmartRouter` is pinned to the correct provider on startup, settings save, and wizard completion.
- **FK error 19 on project creation** — `ProjectsViewModel.PersonalWorkspaceId` was a `static readonly` field evaluated at class-load time using `Environment.UserName` instead of the post-auth `App.SovrantUserId`; changed to a property.

---

## [1.3.0] — 2026-06-22

### Added

- **Admin edit/revert for standard document templates** — admins can edit any DB-backed document template inline on the web `/documents` page and revert to the built-in version; C# Excel-only templates (LoanAmortization, ExpenseReport) are correctly excluded.
- **Monaco editor** for prompt and JSON fields on the web.
- **Admin-gated agent create/edit/clone/delete** on web (was previously unrestricted).

### Fixed

- **Command Center privacy** — private records with `owner_user_id = ''` (rows migrated before Phase 123) were bypassing the mask guard and showing full content; `ShouldMask` now treats any private record with an unknown owner as masked.
- **Command Center audit view** — desktop was unmasking the current user's own private rows; Command Center is an admin audit view so all private rows now show as `(private)` regardless of ownership.
- **Command Center startup state** — desktop opened with the Agents icon selected but Command Center content on the right; startup now lands on User Dashboard with the correct nav group active.
- **Admin edit buttons on Skills and User Document Templates** — buttons had been accidentally commented out; restored with `Session.IsAdmin` guard.
- **Knowledge sub-nav order** — items are now sorted alphabetically (Artifacts, Code Templates, Documents, Memory, Skills, Tools) on both web and desktop.
- **OpenRouterPricingClient startup warning** — pricing fetch no longer runs at startup when no OpenRouter API key is configured.
- **ProcessAgent stdin pipe race** — `IOException: pipe is being closed` no longer thrown when a child process exits before reading its stdin.
- **Migration count assertions** in tests updated (40 → 42) to match V041/V042 migrations.
- **Project-level `NoWarn` overrides** — all `.csproj` files now append to `$(NoWarn)` instead of replacing it, so global suppressions in `Directory.Build.props` take effect everywhere.

### Changed

- **Avalonia 11.3.0 → 12.0.4** — desktop upgraded to Avalonia 12; `Markdown.Avalonia` removed (was unused since April; `SafeMarkdownPresenter` handles all markdown rendering). Avalonia 12 API fixes: `GotFocusEventArgs` → `FocusChangedEventArgs`, `IClipboard.SetTextAsync` → `SetValueAsync(DataFormat.Text, …)`, `TextBox.Watermark` → `PlaceholderText`.
- **Scriban 5.12.0 → 7.2.4** — resolves 1 Critical + 8 High + 3 Moderate CVEs (GHSA-5wr9-m6jw-xx44 and 11 others).
- **Bulk NuGet updates** — `Microsoft.Extensions.*` → 10.0.9, `Microsoft.Data.Sqlite` → 10.0.9, `Markdig` → 1.3.2, `ModelContextProtocol` / `ModelContextProtocol.AspNetCore` → 1.4.0, `CommunityToolkit.Mvvm` → 8.4.2, `Spectre.Console` → 0.57.0, `Markdown.Avalonia` → 11.0.3, xunit / coverlet / `Microsoft.NET.Test.Sdk` updates.
- **SQLitePCLRaw.lib.e_sqlite3 NU1903 suppressed globally** — no patched release exists yet (GHSA-2m69-gcr7-jv3q); suppression tracked in `Directory.Build.props` for removal once 2.1.12+ ships.

---

## [1.2.0] — 2026-06-18

### Added

- **Phase 124 — Auto-generated memory privacy (V042):**
  - `owner_user_id` column added to `session_summaries`, `learned_patterns`, and `instincts` (V042 migration, additive). Auto-generated memories are now stamped with the session owner at write time.
  - Load methods accept `ownerUserId` — query returns `owner_user_id = '' OR owner_user_id = $uid` so legacy unowned rows remain visible to everyone while new rows are scoped to their creator.
  - `SessionEndMemoryHandler` stamps the session owner on summaries at eviction time without filtering the source session load (prevents silent summary drops for sessions created under different ownership).

- **Phase 123 — Workspace memory with public/private scoping (V041):**
  - **V041 migration** adds `owner_user_id` and `is_private` columns to `workspace_memory` (additive; existing rows default to `owner_user_id = ''`, `is_private = 0` / public).
  - **Workspace Memory tab** on the Memory page (web `/memory` and desktop Knowledge → Memory) — shows workspace memory entries with layer badge and privacy icon (🔒/🔓); inline add form with layer selector and private toggle; delete button per entry.
  - **"+ Remember" button** in chat (web and desktop) — opens an inline panel to save a free-text note to workspace memory without needing to know the `/remember` slash command; defaults to private; panel closes automatically after save.
  - **Per-user memory injection** — `ConversationRuntime` auto-resolves the session owner's personal workspace via `IWorkspaceService.GetPersonalAsync` when `SOVRANT_WORKSPACE_ID` env var is not set, so each user's chat session injects their own workspace memories rather than a shared global.
  - **Privacy-aware `ListMemoryAsync`** — accepts `viewerUserId`; returns public entries plus the viewer's own private entries; admin path (null `viewerUserId`) returns all.
  - `MemoryInjector.BuildMemorySectionAsync` receives `ownerUserId` and passes it through to `ListMemoryAsync` for per-user filtering at the DB layer.

- **Phase 120 — Workspace access controls:**
  - **MCP server workspace gating** — each MCP server can be restricted to specific workspaces; sessions in ungated workspaces cannot call that server's tools. Enforcement is at the server layer (connection time), not just the UI.
  - **V040 migration** adds a stable `id` column (UUID surrogate) to `mcp_servers` so gating rules survive server renames; `name` remains the routing key.
  - **Provider profile workspace gating** — provider profiles can be scoped to a workspace; members inherit the profile, non-members cannot use it.
  - Admin UI for MCP workspace gating on web and desktop.

- **Admin navigation redesign (Phases 117–120):**
  - **Platform Integrations** (renamed from Integrations) moved under the Admin section — admin-only on web and desktop.
  - **Providers** moved from Settings to Admin (admin-only).
  - **Command Center** promoted to first item in Admin nav; becomes the default Admin landing page.
  - **Settings** moved from the nav rail to the footer avatar click — declutters the sidebar.
  - **Collapsible sidebar** — rail collapses to icon-only mode on web and desktop.
  - Roadmap entries added for Phase 117 (API endpoint integration) and Phase 118 (bootstrap configuration).

- **PostgreSQL / Supabase foundation:**
  - `PostgresSchema.sql` fully updated to V042 parity — `ADD COLUMN IF NOT EXISTS` guards for all new columns, V040 `mcp_servers.id` backfill (`gen_random_uuid()`), V041/V042 `owner_user_id` semantic comments.
  - **Supabase Auth mirror triggers** (`on_auth_user_created`, `on_auth_user_updated`) — new SUPABASE AUTH EXTENSION section in `PostgresSchema.sql` (Supabase-only, skip on standalone Postgres).
  - Role assignment from `app_metadata` — trigger reads `raw_app_meta_data->>'sovrant_role'` (service-role only; users cannot self-elevate); whitelist enforces `'admin'` only; `on_auth_user_updated` fires on `raw_app_meta_data` changes and syncs role automatically.
  - Commented-out RLS policy skeletons for `workspace_memory`, `session_summaries`, `learned_patterns`, `instincts`.

### Fixed

- **Memory privacy — four security fixes:**
  - `GET /workspaces/{id}/memory` was returning private entries to all workspace members — `viewerUserId` now passed to `ListMemoryAsync`.
  - Admin session evict loop was stripping the `##userId` pool-key suffix before calling `FireSessionEnd`, causing session-end memory to be written without an owner.
  - `SessionEndMemoryHandler` was passing `ownerUserId` to `LoadAsync`, causing silent summary drops for sessions created under different ownership.
  - `/remember` was saving patterns and instincts with `owner_user_id = ''`, making them globally visible — `ownerUserId` now threaded through `SlashCommandDispatcher` → `RememberCommand` via a default interface method overload (zero changes to the 28 other command implementations).
- Dashboard was showing only the last 7 days of own activity.
- Command Center was showing only one row due to a 7-day history window — extended to 30 days across sessions, missions, and agent runs.
- Privacy lock column missing from dashboard grid (web + desktop).
- Remember panel not closing automatically after save.
- Remember Save button remained disabled until the privacy checkbox was toggled — fixed by using `@bind:event="oninput"` on the textarea.
- Settings icon bar padding incorrect after Connect button removal.

### Changed

- `persistence.md` overhauled from V030/2026-05-09 to V042/2026-06-18: three-mode architecture description (SQLite / standalone Postgres / Supabase), step-by-step setup guides for both Postgres modes, corrected file layout, new environment variable tables (`SOVRANT_POSTGRES_URL`, `SUPABASE_ANON_KEY`, `SUPABASE_SERVICE_ROLE_KEY`), updated known concerns.
- README updated with workspace provider gating documentation.
- Admin bootstrap procedure on Supabase changed from direct `UPDATE public.users` to `jsonb_set` on `auth.users.raw_app_meta_data` — trigger syncs role automatically; direct role writes on `public.users` are now explicitly discouraged.

### Schema

| Migration | Change |
|-----------|--------|
| V040 | `mcp_servers.id` — stable UUID surrogate key |
| V041 | `workspace_memory.owner_user_id` + `is_private` — per-user note privacy |
| V042 | `session_summaries`, `learned_patterns`, `instincts` — `owner_user_id` for memory ownership scoping |

---

## [1.1.0] — 2026-06-15

### Added

- **Phase 96 — Keystore in DB (V039):** master AES-256-GCM key moved from `.keystore` disk file into a `keystore` SQLite table.
  - V039 migration adds `keystore (scope TEXT PK, key_hex TEXT, created_at TEXT)`.
  - `SqliteCredentialStore.LoadOrCreateKeyAsync` reads key from DB first; one-time migration reads legacy `.keystore` file, writes to DB, then best-effort deletes the file.
  - `BootstrapConfig.KeystorePath` renamed to `LegacyKeystorePath`; `SOVRANT_KEYSTORE_PATH` env var still honoured for the migration path.
  - All credentials (MCP server configs, env vars, API keys) are encrypted at rest in a single DB file with no external key file dependency.

- **Phase 96 — MCP runtime variables:** per-server env var editor on Web and Desktop.
  - Inline key/value editor in the server detail pane (Integrations → Connected tab). Edit mode shows existing vars as editable rows; Save fetches the full server config and updates only the `Env` dict; Cancel discards.
  - `+ Add Variable` button adds blank rows; `✕` removes a row.
  - `KEY=VALUE` textarea in the stdio add form — env vars set at creation time.
  - JSON paste (`mcpServers` block) already populated `Env` from the `env` field; feedback message now reports env var count: `Imported: 'server' (12 env vars).`
  - `EnvVarRowViewModel` observable class for Desktop MVVM two-way binding.

- **Postgres store parity (V030–V039):** `PostgresSchema.sql` updated to match all SQLite migrations through V039 — all new tables, columns, and indexes present so Postgres deployments can run alongside SQLite without schema divergence.

### Fixed

- Agent badge in chat header was not scoped to the current session — opening a second session could show the wrong agent name in the badge.
- MCP env vars list on Desktop not refreshing after save.
- MCP env var delete button mispositioned causing horizontal scroll on Desktop.

### Schema

| Migration | Change |
|-----------|--------|
| V039 | `keystore` — AES-256-GCM master key in DB (migrated from `.keystore` file on first boot; new installs never create the file) |

---

## [1.0.2] — 2026-05-26

### Changed

- **Phase 107 — Integration connection audit:** all 19 gallery entries audited and corrected.
  - Composio: API key header corrected (`Authorization` → `x-api-key`).
  - Zapier: stale endpoint URL removed; replaced with user-supplied endpoint from Zapier dashboard; OAuth flag added.
  - GitHub: env var corrected (`GITHUB_TOKEN` → `GITHUB_PERSONAL_ACCESS_TOKEN`); deprecation note added.
  - Linear: switched from non-existent `@linear/mcp-server` npm package to Linear's official remote HTTP endpoint (`https://mcp.linear.app/mcp`) with OAuth flag.
  - Snowflake: package name corrected (`snowflake-mcp-server` → `snowflake-mcp`); description updated to list all 6 required env vars.
  - Optimizely CMS: removed — no installable npm package exists.
  - OAuth badge added to connect forms (Web + Desktop) for Zapier, Linear, Supabase, Sitecore Marketer, and Adobe AEM.

### Added

- `docs/integration-connection-matrix.md` — connection status, credential fields, and open issues for all gallery integrations; serves as the acceptance gate going forward.

---

## [1.0.1] — 2026-05-26

### Added

- **Phase 106 — Agent identity in chat:** agent name is now persisted to the
  `sessions` table (V031 migration: `agent_name` column) and restored on
  session resume.  Both Web and Desktop surfaces show the active agent:
  - **Chat hero state** — "Chatting with [AgentName]" badge when the session
    is scoped to a named agent (Web + Desktop).
  - **Top context bar** — permanent agent pill visible on all pages while
    a scoped session is active (Web + Desktop).
  - Agent context is cleared when the user starts a fresh session and
    restored automatically when resuming a previous agent-scoped session.

---

## [1.0.0] — 2026-05-26

First stable release. Combines the 0.10.0 milestone bump with the Phase 98/99
feature work completed on the same day.

### Added

- **User Dashboard** (`/dashboard`) — personal cross-workspace activity view
  showing own public ("Shared"), own private, and teammates' public records.
  Other users' private records are excluded entirely. Backed by
  `UserDashboardAggregator` and `GET /v1/user-dashboard/state`. Reached via
  👤 rail nav icon on Web and Desktop.
- **Per-record privacy toggles** — any session, agent run, or mission can be
  marked private. Private records are visible only to the owner. On the
  Command Center they appear as masked rows (title/content hidden); on the
  User Dashboard they are excluded from all other users' views. Server-side
  enforcement via `is_private` column (V030 migration).
- Command Center and User Dashboard: paginated grid, header timestamp, 30-second
  auto-refresh, page-preserve on refresh/navigation, guide panels.
- User Dashboard guide panel; Command Center guide text wrapping fix.

### Changed

- Default provider in setup wizard and admin UI changed from OpenRouter to OpenAI.
- Command Center poll interval changed from 2 seconds to 30 seconds.
- Dashboard "Shared" stat redefined as own public items (not others' activity).
- User Dashboard moved to first nav position on both Web and Desktop.
- Masked Command Center rows are non-clickable.
- Desktop User Dashboard nav button uses 📊 bar-chart icon.
- Sidebar stop button only shown for actively running sessions.

### Fixed

- Privacy toggle state no longer lost when set before sending the first message.
- Dashboard Shared stat count now matches the grid row count.
- Desktop pager position and last-updated label corrected.
- User Dashboard stat row fits 6 tiles on narrow viewports.

---

## [0.9.9] — 2026-05-25

### Added

- **Integrations Gallery expansions:**
  - Sitecore (GraphQL Content Delivery, Community MCP, Marketer MCP) — consolidated
    into a single grouped card with Community/Commercial tabs.
  - Adobe AEM, Optimizely CMS, Snowflake added to catalog.
  - Snowflake repositioned alongside PostgreSQL and Supabase in the Platform tier.
- Multi-file artifact runs grouped into folder items on Web and Desktop Artifacts view.
- `/chat` route alias so Documents "Chat to create" deep-link works without
  polluting the browser URL; prompt seeded via `ChatSeedService`.

### Changed

- Web System Integrations styling aligned with Desktop (dot + pill status indicators).
- Integrations outcome-badges replaced with colored status dots.
- Code Scaffolding page removed from Web and Desktop nav (functionality available
  via chat and the scaffolding tools directly).
- Documents UX: Generate prompt moved to top of detail pane; JSON textarea
  replaced with chat-to-create primary flow.
- MCP server opt-in toggle removed from Desktop Projects panel.
- Projects rail icon changed from 🏗 to 🗂️ on Web and Desktop.

### Fixed

- Zip artifact download in Chrome (buffered into MemoryStream before sending).
- Sitecore Community MCP auth — `AUTORIZATION_HEADER` env var optional.
- Integrations page icon conflicts (Supabase, Zapier, Groq).

---

## [0.9.8] — 2026-05-23

### Added

- **Phase 40C — Supabase / PostgreSQL backend (optional):**
  - Admin → System Integrations UI (Web + Desktop) with Test Connection,
    Initialize Schema, Migrate Data from SQLite, Switch/Revert actions.
  - `PostgresSessionStore` and `PostgresCredentialStore` in `Sovrant.Storage.Postgres`.
  - `PostgresSchemaInitializer` — embedded DDL matching SQLite migrations V001–V029.
  - `SqliteToPostgresMigrator` — idempotent copy of sessions, entries, and credentials.
  - Boot-time DI switch: two-phase bootstrap reads SQLite credentials first, then
    optionally overrides `ISessionStore` + `ICredentialStore` with Postgres.
- **Phase 73 — Code scaffolding (complete):**
  - 21 project templates: Node/TS, .NET (standard + Blazor + worker), Python, Go,
    Rust, Java, Kotlin, Ruby, Swift, Lua, Zig, C++/CMake, Node monorepo.
  - `CodeCreateTool`, `CodeCreateMultiTool` (multi-component generation),
    `CodeListTemplatesTool`, `ScaffoldManifestValidator`.
  - Artifact zip download via CLI, Web, and Desktop.
  - 235 golden-path + manifest validation tests.
- **Phase 50 — OpenClaw federation:**
  - `SwarmFederationMode` enum (Silo / Federated / ManagerLed).
  - `OpenClawBusClient`, `RouteResolver`, `ListChildrenAsync`.
  - V029 migration adds `parent_swarm_id` to `swarm_events`.
  - New REST endpoints: `POST /v1/swarm/manager`, `GET /v1/swarm/openclaw/routes`,
    `GET /v1/swarm/{id}/children`.
  - `swarm-manager` agent template.
- **Session-level MCP opt-in** lifted to persistent context bar (Desktop
  `WorkspacePanelView`, Web `TopContextBar`) — replaces per-chat MCP selector.
- Command Center: Owner column resolves `userId` → username/email.
- Agent run prompt stored on `agent_runs` (V028) and rendered as run title
  with agent name badge in Recent Runs on Web and Desktop.

### Changed

- MCP switcher redesigned to match workspace/project switcher style; always
  visible in context bar with Integrations deep-link when no servers are connected.

### Fixed

- Desktop: clickable links and missing messages on session resume.
- Integrations: browser autofill prevention on all MCP server credential inputs.
- Integrations: duplicate Filesystem catalog entries removed.
- Command Center: grid widened; session owners shown correctly.
- Web: autofill prevention, input sizing, MCP flyout light-dismiss.

---

## [0.9.7] — 2026-05-20

### Added

- **Phase 87 — Artifacts-by-default (complete):** workspace-first artifact layout
  with workspace/project routing; auto-save large chat code blocks as artifacts;
  artifact tool writes rendered as download cards in Web and Desktop.
- **Phase 86 — Background session continuation:** sessions remain live across
  page navigation and session switches; always-on (settings UI removed).

---

## [0.9.6] — 2026-05-19

### Added

- **Phase 92 — Active background sessions:** up to 5 concurrent live tasks with
  return-anytime results; DB-backed cap configurable via Settings UI on Web and Desktop.
- Workspace role (Admin / Member) shown in user chip instead of hardcoded "Personal".

---

## [0.9.5] — 2026-05-18

### Added

- **Phase 95 — Integrations Gallery:** catalog-first MCP onramp with 14 integrations
  across Automation (Composio, n8n, Zapier, Make), Platform (GitHub, Slack, Notion,
  Linear, Stripe, PostgreSQL, Supabase, Filesystem), and Search (Brave, Exa, Tavily)
  tiers. Encrypted credential keystore for all MCP server configs. Web + Desktop parity.
- **Phase 94 — Orchestration Studio:** compose and run teams from the UI; team +
  member create forms; Run button with task prompt on Web and Desktop.
- **Phase 79 — Agents page:** in-app create/edit/clone/delete of agent definitions
  (silent copy-on-write for built-ins); Launch Chat and Run one-shot actions;
  agent-scoped chat experience.
- Model switcher: shows configured vs available-to-configure providers; deep-link
  to Settings → Providers tab with pre-selected provider for unconfigured entries.
- MCP server configs encrypted at rest via `ICredentialStore` (no plaintext in DB).
- Admin: hard-delete user, disable/delete confirmation dialogs (Web + Desktop).
- Interactive chat UX improvements; artifact simplification.
- `SECURITY.md` and `CONTRIBUTING.md` added for public release.

### Fixed

- Workspace root directory created at store initialization.
- Artifact/document system prompt strengthened to force immediate tool use.
- Agents page: Run one-shot card moved above markdown detail on Desktop.
- Orchestration: form input widths and gap on Web.

---

## [0.9.4] — 2026-05-16

### Added

- `SECURITY.md` security policy and disclosure process.
- `CONTRIBUTING.md` contribution guide.

### Fixed

- README: corrected endpoint count to 141; removed stale server env var instructions.
- Various README and docs cleanup.

---

## [0.9.3] — 2026-05-16

Internal release candidate. Not formally tagged but represents the state shipped
to UAT before the public release prep.

### Added

- **Phase 85 — Identity & login parity:** per-user `svt_*` bearer tokens, Argon2id
  password hashing, admin pages (Web + Desktop), CLI `login` / `logout` / `whoami`,
  first-user admin bootstrap, open-registration and admin-approval toggles.
- **Phase 93 — Configuration boundary audit:** `sovrant.config` removed entirely;
  all bootstrap knobs are env vars; `routing.json` → env vars + `workspace_settings`;
  `swarm.json` → `workspace_settings`; `config-audit.md` policy doc.
- Phase 97 — TLS/SSL: Kestrel HTTPS with PEM/PFX cert support, HTTPS redirect,
  configurable port via `SOVRANT_TLS_*` env vars.
- Phase 40C step A — System Integrations admin section scaffolded.

### Changed

- License Change Date moved to 2029-05-15.
- Legacy `SOVRANT_TOKEN` env var and dead static-token paths removed.
- `tools/ReadDb` admin-reset binary removed.

### Fixed

- Cross-user provider profile leakage: workspace provider profiles now correctly
  scoped so non-members cannot see another workspace's keys.
- Settings API key field starts blank on every load (no stale value shown).
- Admin registration toggles fixed on Web.

---

## [0.9.2 and earlier] — 2026-04-03 to 2026-05-15

Pre-release development. Major phases completed during this period:

| Phase | Feature |
|---|---|
| Phase 98 / V030 | User Dashboard + `is_private` (shipped in 1.0.0) |
| Phase 92 | Active background sessions (up to 5 concurrent) |
| Phase 90 | Public release readiness, Command Center cockpit polish |
| Phase 89 | Command Center — live aggregated cockpit surface |
| Phase 88 | Settings & provider profile consolidation (one disk config) |
| Phase 87 | Artifacts-by-default + workspace identity unification |
| Phase 86 | Background session continuation |
| Phase 85 | Identity & login parity — multi-user auth |
| Phase 84 | Prompt library: reusable parameterised templates |
| Phase 82 | Web search architecture overhaul |
| Phase 79 | Agents page: in-app create/edit of agent definitions |
| Phase 78 | Team run profiles (run mode, concurrency, quality gate) |
| Phase 73 | Code scaffolding — 21 project templates |
| Phase 67 | Autonomous driver layer (`LlmAutonomousDriver`, `SwarmAutonomousDriver`) |
| Phase 66 | Document generation — 6 generators, 44 templates, 7 verticals |
| Phase 63 | DI audit + pluggability hardening; MCP v1.2.0 protocol additions |
| Phase 61 | Remote server mode — SignalR hub, `AddSovrantClient()`, dual embedded/remote |
| Phase 59 | Agentic loop hardening — intent classification, plan approval, governance |
| Phase 58 | Trust Boundary — sanitization + ethics + intent as unified pipeline |
| Phase 57 | Inter-agent coordination — PM agents, `GroupMailbox`, `PMCoordinator` |
| Phase 56 | Web application — Blazor Server, 15 pages, port 5100 |
| Phase 55 | Cost tracking — OpenRouter pricing, budgets, JSONL metrics, `/cost` CLI |
| Phase 54 | Model capability registry — layered resolution, Gemma 4 support |
| Phase 53 | Scoped artifact storage — workspace-first layout, `/v1/artifacts` API |
| Phase 52 | Unified agent orchestration — `SqliteTeamRegistry`, `AgentOrchestrator`, run ledger |
| Phase 51 | Mission engine — durable goals, re-planning, acceptance gates, event journal |
| Phase 50 | OpenClaw federation bus (shipped in 0.9.8) |
| Phase 48 | SmartRouter — health/latency/cost scoring, intent-aware model tier routing |
| Phase 44 | Desktop application — Avalonia, 15 pages, streaming chat, dark/light theme |
| Phase 43 | Windows PowerShell native integration — cwd persistence, version detection |
| Phase 42.5 | Database lifecycle CLI — `sovrant db status/version/migrate/backup/inspect` |
| Phase 41 | Agent artifact tools — isolated produce-and-deposit pattern |
| Phase 40C | Supabase/Postgres optional backend (shipped in 0.9.8) |
| Phase 38 | Per-user token auth and database hardening |
| Phases 35–37 | Workspaces, projects, and user management |
| Phase 32 | SQLite persistence layer — 5 initial migrations, 26+ tables |
| Phase 29 | Swarm orchestrator — auto-decomposition, DAG execution, quality gate |
| Phase 28 | Eval framework — 3 grader types, pass@k metrics |
| Phase 27 | Multi-layered memory system |
| Phase 26 | Skills system — 32 composable workflow packages |
| Phase 25 | Governance, security monitoring, and audit |
| Phases 18–19 | Multi-agent orchestration: isolated + shared backends, team tools |
| Phase 17 | MCP OAuth authentication |
| Phase 16 | Dynamic MCP tool proxy (`MCPTool`) |
| Phase 15 | MCP server mode (stdio JSON-RPC 2.0) |
| Phase 13 | Frontend TypeScript SDK, structured diff view, session export |
| Phase 12 | Slack / webhook integration |
| Phase 11 | CI/CD pipeline integration (`--ci` flag, GitHub Actions, GitLab CI) |
| Phase 10 | LSP integration — 5 tools, 18 languages |
| Phases 7–9 | Security hardening, session lifecycle, multi-tenant credentials, rate limiting |
| Phases 1–6 | Initial build: agentic runtime, SmartRouter, 22 tools, CLI REPL, HTTP server |
