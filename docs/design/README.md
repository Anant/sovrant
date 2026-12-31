# Design

This folder is the design record for Sovrant's user-facing surfaces. It exists to let anyone — human or agent — **verify a design before and after it ships**, without running the app.

**Scope note:** most entries below describe changes actually applied to production code (`src/Sovrant.Web`, `src/Sovrant.Desktop`), committed and pushed to `development` — not just edits to `web.html`/`desktop.html`. The two mock files stay the source of truth for what a screen *should* look like; the dated sections are the log of real code being brought in line with them. See "Production code touched by this work" below for the full commit-by-commit list.

## The mock files

- **`web.html`** — every Web screen.
- **`desktop.html`** — every Desktop screen.

Open either in a browser; no build step. Pick a screen from the index on the left. Each entry is tagged with the pattern that renders it.

A third file, **`cli.html`**, holds command line screens. So far it covers providers, models and first-run setup (see "Command line: providers, models and first-run setup" at the end of this file).

## 23 screens, 5 patterns

The destinations behind the nav are not 23 designs. They're five patterns plus data:

| Pattern | Screens | What it is |
|---|---|---|
| **Browse** | 15 | Searchable list beside a detail pane. Artifacts, Code Templates, Documents, Memory, Skills, Tools, Agents Agents, Orchestration, Workflows, Project page (Phase 149: with a tab strip), Users, Workspaces, Providers, Platform Integrations, System Integrations. |
| **Overview** | 2 | Stat tiles over an activity table. Dashboard (scoped to you), Command Center (scoped to everyone). |
| **Settings** | 4 | Sectioned cards of labelled rows, each row one control plus the sentence explaining it. Settings, Governance, Trust Boundary, Diagnostics. |
| **Conversation** | 1 | Chat. Genuinely its own shape — welcome state, thread, collapsed work strips, composer. |
| **Entry** | 1 | Login. The only screen with no rail. |

(Was 21/13/4 until 2026-09-01 — Orchestration existed as its own nav destination the whole time but was never counted in the running total, on top of being mis-tagged Settings. Was 22/14 until 2026-09-04 — Workflows added as a new screen, see below.)

This is the point of the folder. Those pages were each built standalone — they share no layout classes today, which is exactly why they drift. Designing the pattern once and treating each screen as pattern + data is what stops it.

**When adding a screen, use an existing pattern.** A new pattern needs a reason the existing four can't express it.

## Orchestration was mis-tagged Settings (fixed 2026-09-01)

Caught by inspection, not code — Orchestration was rendering as a bare Settings screen (two sections, "Team run profile" and "Swarm") with no team list, no Run panel, no Members. The real page (`Orchestration.razor`) is a full Browse screen: a searchable team list on the left, and a detail pane with three sections (Run, Run Profile, Members) instead of Browse's usual single key/value block. The extra section count is what made it read as Settings — the shell was Browse the whole time.

Fixed in the mock only (design-only pass, no `src/` changes): `S.orchestration` now carries a real team (`test` · Parallel · 1 agent) and renders through `browseHTML()` like every other list screen, with a dedicated detail-pane renderer (`orchTeamDetailHTML`) for the three-section content. "Swarm Defaults" — a real second view of this same screen in the actual product, not a separate destination — is wired up as a **Team / Defaults** toggle next to Chat's existing Thread/Welcome toggle (both now share one generalized `#screenToggle` control instead of a Chat-only one). Two new line icons (`I.seq` three horizontal lines, `I.par` three vertical lines) join the existing package icon for the Sequential/Parallel/Swarm mode badge — matching the icons already shipped in real `Orchestration.razor` during the emoji-cleanup pass.

Not modeled in the mock, deliberately: the "New Team" and "Add Member" inline forms. Those are transient interaction states (open a form, fill it, submit), not distinct screens — same reasoning as why the mock doesn't model a loading spinner or a validation-error state for every button elsewhere.

**Fixed (2026-09-01):** the ⚙ gear emoji on both platforms' "Swarm defaults" button — `Orchestration.razor:16` (`&#x2699;`) and its exact twin on Desktop, `OrchestrationView.axaml:15` (also `&#x2699;`, missed by the same earlier sweep since it never actually opened this file). Both now use the same package/box icon as "Swarm Defaults" everywhere else — reused directly on Web, and via the existing `IconSwarm` `StreamGeometry` on Desktop. Kept the existing gear-button interaction (still opens the same Swarm Defaults panel via `ToggleSwarmConfig`/`ToggleSwarmConfigCommand`) rather than also swapping it for the mock's Team/Defaults toggle — that's a bigger interaction change than "fix the emoji" asked for, still worth doing as its own follow-up. Verified live: button renders the box icon correctly and still opens the real Swarm Defaults panel.

**Fixed (2026-09-02):** the deferred follow-up above — the single gear button is now the mock's actual **Team / Defaults** toggle on both platforms, matching the mock exactly. `Orchestration.razor`: `ToggleSwarmConfig()` split into `ShowTeamView()`/`ShowDefaultsView()`; header now shows `Team`/`Defaults`/`+ New` using the existing `.btn-sm.btn-primary`/`.btn-outline` classes (filled when active, outlined otherwise), Defaults panel's Close button now calls `ShowTeamView`. `OrchestrationViewModel.cs`: same split (`ToggleSwarmConfigCommand` → `ShowTeamViewCommand`/`ShowDefaultsViewCommand`); `OrchestrationView.axaml` header/drawer-Close buttons rebound accordingly. Desktop has no CSS classes to reuse, so the active/inactive fill is done with `BoolToTabBrushConverter` (`Converters/BoolToTabBrushConverter.cs`) — extended in this pass from a single hardcoded BrandPrimary/Transparent background converter into a parameterized one (`ActiveResource`/`InactiveResource`), plus a new `.Foreground` instance (white on the filled tab, `TextPrimary` otherwise), mirroring the existing `NavActiveBrushConverter` pattern already used for sub-nav active states. Caught and fixed one bug surfaced by this: the converter looked up resources via `app.Styles.TryGetResource`, which can't see resources declared in `Application.Resources` (where `BrandPrimary`/`TextPrimary` actually live) — silently fell through to transparent for both buttons. Fixed to `app.TryGetResource`, matching the working pattern in `NavActiveBrushConverter`. Verified live on Web (Chrome); verified live on Desktop up through the button restyle (Team filled/Defaults outlined, both readable) before window-focus contention from another app on screen interrupted further click-through — the click path itself is unchanged from the already-verified `ShowSwarmConfig` binding the old gear button used, so not re-litigated further.

Verified live in Chrome, both platforms: team list renders with the mode badge, Run/Run Profile/Members all present in the detail pane, Team/Defaults toggle switches correctly, parity holds at 49 changed lines (chrome-only, confirmed line-by-line).

## Parity

**Web and Desktop should match as closely as each platform allows.** `desktop.html` is generated from `web.html` with only the platform chrome swapped — browser tab strip and address bar become a native titlebar and window controls. A diff of the two files should show *only* those chrome lines, the title/heading, and the theme storage key. Anything else that differs is drift.

Current state: 49 changed lines, all accounted for by that list.

## Mark placement (decided 2026-08-28)

The "S"-in-a-square mark showed up everywhere — rail brand row on every screen, 54px on Login — which was wrong. It's brand chrome, not navigation, and repeating it added nothing a user needed. **The mark now appears in exactly two places, both platform chrome, neither one app content:**

- **Web** — the browser tab favicon (`.fav` in the tabstrip mock).
- **Desktop** — the native titlebar/window icon (`.tico` in the titlebar mock; real code already sets this via `Window.Icon`).

Everywhere else — the rail (both platforms) and the Login header — now carries no brand element at all, not even the "Sovrant" wordmark. It's redundant: the tab/titlebar already names the app, and the rail's first visible thing is now the first nav destination, Dashboard. The brand row itself is gone too, not just its contents — the collapse toggle floats on the rail's own border edge instead of owning a header row, so there's no blank space above Dashboard. Shipped in both `web.html`/`desktop.html` and in real code: `MainLayout.razor` + `sovrant.css` on Web, `MainWindow.axaml` on Desktop (Login already had no mark on either platform).

**Resolved (2026-09-01):** the "S" letterform is gone. Explored four abstract concepts (Flow/Orbit/Weave/Monogram) via a side-by-side comparison artifact shown at actual favicon/titlebar sizes — landed on reusing the app's existing lightning-bolt-in-purple-square (`Sovrant.Desktop/Assets/icon.png`, orange `#FF9800` on brand purple `#6D52C6`) rather than commissioning new artwork. That asset already existed as the Desktop window icon; it's now also `Sovrant.Web/wwwroot/favicon.ico`.

One format correction along the way: the first pass shipped an SVG favicon, which modern Chrome/Firefox/Edge support but isn't the actual standard — `.ico` is what browsers request by default and what every browser supports. Regenerated as a proper multi-resolution `.ico` (16/32/48/64/128/256px, via Pillow) from the same source PNG. `web.html`/`desktop.html`'s `.fav`/`.tico` swatches now show the bolt shape (a standard "zap" icon path, filled orange) instead of the placeholder letter.

## Chat: mark reuse + emoji removed (2026-08-31)

A screen-by-screen review against the mark-placement rule above found it was already being violated on the highest-traffic screen: Chat's empty-state hero and every assistant message avatar reused the brand-mark treatment (a colored square with a bold glyph — ⚡ in real code, "S" in the mock), and the six welcome-state suggestion tiles used raw emoji (🤖🤝🌀🎯🎼🔗) despite the nav redesign's "real icons, not emoji" standard.

Fixed on both platforms, matching the pattern already used for the rest of the app: the hero icon and every assistant avatar now render the same chat-bubble line icon used in the rail's own Chat nav item, in neutral (not brand-colored) styling — no square, no letter, no color fill. The six suggestion tiles use the same reused-icon-set approach as the rail (agents/projects/box/refresh/chevron/paperclip icons, matching web `I.*` icon keys and Desktop's `NavIcons.axaml` `StreamGeometry` resources).

`web.html`/`desktop.html` also gained a **Thread / Welcome** toggle on the Chat screen (visible only when Chat is selected) so the mock can actually demonstrate both states the Conversation pattern claims to have — previously `.welcome`/`.wm` CSS existed but was never rendered by `chatHTML()`.

Shipped in: `Chat.razor` + `ChatMessage.razor` + `sovrant.css` on Web; `ChatView.axaml` + `NavIcons.axaml` (4 new `StreamGeometry` keys: `IconSwarm`, `IconMission`, `IconOrchestrate`, `IconConnect`) on Desktop.

**Known remaining emoji** (out of scope for this pass — tracked for the next screen in the rotation): `Chat.razor`'s privacy lock icons (🔒/🔓) and error-banner warning triangle (⚠), plus raw emoji still present in `TopContextBar`, `Artifacts`, `Agents`, `Memory`, `DocumentArtifactCard`, `Orchestration`, `Setup` (Web) and their Desktop equivalents.

## Overview: emoji removed (2026-08-31)

Dashboard and Command Center (`UserDashboard.razor`/`CommandCenter.razor` on Web, `UserDashboardView.axaml`/`CommandCenterView.axaml` on Desktop) both used a `KindIcon()` helper returning one of five emoji (🎯👥🤖💬🔗) prefixed onto every kind pill, plus 🔒/🔓/&#x1F512; for privacy state and ⚠ on the error banner. `web.html`/`desktop.html` never had this problem — the mock's kind pill was always plain text, no icon — so real code was the one out of step here, not the mock.

Fixed to match the mock: `KindIcon()` deleted entirely (both Razor methods, both Desktop `KindIcon` properties/converters-in-XAML) — kind pills now show plain text only. Privacy lock/unlock and the warning-triangle are real line icons now, not emoji: Web inlines SVG directly (browser-rendered, no conversion risk); Desktop gained `IconLock`/`IconUnlock` `StreamGeometry` resources in `NavIcons.axaml`, verified by pixel-sampling the rendered window (padlock shape confirmed correct) and by exercising the equivalent Web toggle (same path logic) since the Desktop click didn't land precisely enough to re-verify interactively.

**Known remaining emoji** (Agents/Browse pattern, next in rotation): the shared `BoolToLockIconConverter`/`BoolToPrivacyLabelConverter` (Desktop) still return 🔒/🔓 text for `AgentsView.axaml` and one more `ChatView.axaml` site (the session-level privacy toggle, distinct from the message-avatar fix already shipped) — left alone this pass since changing the shared converter would require updating all three call sites together to avoid breaking the two not yet in scope.

## Browse: emoji removed (2026-08-31)

Swept the rest of the Browse pattern (Artifacts, Documents, Memory, Agents, Projects, Users/Admin, Workspaces, System Integrations, Platform Integrations — Skills/Tools/Code Templates/Providers were already clean). Same finding as the other two passes: `web.html` never had any of these emoji, so this was real code drifting from the design record. Fixed: warning-triangle error banners (10 files), folder icon (Artifacts), chat-bubble icon (Documents' "Chat to create", Agents' "Launch chat"), lock/unlock (Memory notes, Agents' own-run privacy toggle), a generic package icon replacing the PostgreSQL/Supabase mascot emoji (System Integrations), and a refresh icon replacing the OAuth "waiting" spinner (Platform Integrations). Every icon reused path data already proven earlier this session — no new hand-drawn geometry this pass.

**Left alone, deliberately:** the ✕ close/remove glyph used across ~6 sites (Integrations, WorkspacesAdmin, AdminView). That's a plain typographic symbol (same category as the → ▲▼ sort/link glyphs already in the codebase), not a pictorial emoji — outside what the "real icons, not emoji" standard is targeting.

**Verification gap:** Web was fully verified live (Artifacts, Documents, Memory, Agents, System Integrations) in Chrome, including exercising interactive states. Desktop's build is clean and every icon geometry is one already pixel/screenshot-verified earlier this session, but live interactive verification of this pass's Desktop screens (Documents, Memory, System Integrations, Integrations) wasn't completed — `SetForegroundWindow` silently failed to focus the app window from the automation context, and synthetic clicks were confirmed (via `GetForegroundWindow`) to be landing elsewhere. Stopped immediately rather than continue clicking blindly; worth a manual look next time the app is open.

## Settings: emoji removed (2026-09-01)

Swept the last pattern — Governance, Trust Boundary, Diagnostics, Settings, and Orchestration. Only Orchestration had emoji: `ModeIcon()` returned one of three C# unicode escapes (`\U0001F465` people, `⚡` bolt, `\U0001F41D` bee) for the Sequential/Parallel/Swarm run-mode badges, plus one hardcoded bee on the "Swarm Defaults" badge. The other four screens, and Orchestration's Desktop counterpart, were already clean — Desktop's run-mode picker is a plain-text `ComboBox` with no icons at all.

Fixed on Web only (nothing to fix on Desktop): Sequential is now three horizontal lines (a "steps in order" glyph), Parallel is three vertical lines, Swarm reuses the same package icon from the Chat/System-Integrations passes. All three are plain straight-line geometry — no arcs, zero hand-drawing risk. `ModeIcon()` now returns inline SVG markup rendered via `MarkupString`, the same pattern used for Chat's suggestion tiles. Verified live in Chrome: both the team-list badge and the detail-header badge render the new icon correctly.

This closes out the pattern-by-pattern sweep from the review two turns back (Conversation → Overview → Browse → Settings).

## Cleanup pass: deferred converter + Login bugs (2026-09-01)

Closed out everything the sweep had left open:

- **Shared `BoolToLockIconConverter` (Desktop).** Now returns the `IconLock`/`IconUnlock` `StreamGeometry` from `NavIcons.axaml` (via the same `Application.Current.TryGetResource` pattern already used by `BoolToBrushConverter`/`NavActiveBrushConverter`), instead of 🔒/🔓 text. All three call sites updated to bind a `Path.Data` instead of a `TextBlock.Text`: `AgentsView.axaml`, and `ChatView.axaml`'s session-level privacy toggle (distinct from the message-avatar mark fixed in the Chat pass).
- **Web's `Chat.razor` had two more emoji this whole sweep missed**, caught while touching the file for the item above: the session-level privacy toggle (🔒/🔓, the Web twin of the Desktop fix) and the remember-form's "🔒 Private" checkbox label. Fixed the same way as their Dashboard/Memory/Agents equivalents. Also fixed `Chat.razor`'s error-banner ⚠, explicitly deferred at the end of the original Chat pass — closes that loop too.
- **`LoginWindow.axaml` (Desktop), the two bugs tracked since the original design review:** `Background="{DynamicResource BackgroundBrush}"` → `SurfaceBackground` (the old key doesn't exist in either theme file, so `DynamicResource` was failing silently and the window never got its themed background), and hardcoded `Foreground="Red"` → `{DynamicResource StatusFail}`.

Web verified live in Chrome (private toggle, remember-form checkbox — both render the new icon correctly on a fresh tab). Desktop builds clean; the `BoolToLockIconConverter`/`LoginWindow` fixes weren't re-verified live this round — same `SetForegroundWindow` automation limitation as the Browse pass, and the icon geometry itself was already pixel-confirmed from the Overview pass.

**Still open:** the ✕ typographic close/remove glyph (left alone everywhere, deliberately — not a pictorial-emoji violation).

## Production code touched by this work

Everything from the nav-mark cleanup through the pattern sweep, in commit order — 8 commits, 33 production files across both platforms, all pushed directly to `development` (this repo's normal workflow, not a deviation):

| Commit | What it shipped |
|---|---|
| `5038190`, `48ff6e2` | Nav mark/toggle cleanup — `MainLayout.razor`+CSS (Web), `MainWindow.axaml` (Desktop), both mocks |
| `1ad8c9d` | Chat: mark reuse + emoji removed — `Chat.razor`, `ChatMessage.razor` (Web); `ChatView.axaml` + 4 new `NavIcons.axaml` resources (Desktop) |
| `15fea93` | Overview: emoji removed — `UserDashboard.razor`, `CommandCenter.razor` (Web); `UserDashboardView.axaml`, `CommandCenterView.axaml` + both ViewModels (Desktop) |
| `c99920a` | Browse: emoji removed across 9 screens — `Artifacts`, `Documents`, `Memory`, `Agents`, `Projects`, `Admin`, `Workspaces`, `WorkspacesAdmin`, `SystemIntegrations`, `Integrations` (Web); `DocumentsView`, `MemoryView`, `SystemIntegrationsView`, `IntegrationsView` (Desktop) |
| `5e58296` | Settings: emoji removed — `Orchestration.razor` run-mode badges |
| `5b711ce` | Deferred converter + Login bugs — `BoolToLockIconConverter.cs`, `AgentsView.axaml`, `ChatView.axaml` (Desktop); more of `Chat.razor` (Web); `LoginWindow.axaml`'s two theming bugs |
| `bbeead6` | Web favicon — `App.razor`, new `favicon.ico` |

Every commit above was scoped to the emoji/mark-cleanup review from `docs/design/README.md`'s own findings — nothing unrelated rode along. Full readout available via `git log --oneline 3484766..HEAD` (`3484766` is the two-file mock consolidation this log starts counting from).

## Screen-by-screen visual pass (2026-09-01)

Went through all 5 patterns in the browser — Login, Dashboard (Overview), Chat, Artifacts and Users (Browse), Orchestration and Diagnostics (Settings, as tagged at the time) — checking for genuine design roughness now that the emoji/mark sweep is done: layout, spacing, hierarchy, semantic color use. Nothing found worth changing. The pattern-once approach is holding: every screen checked reads as the same design system, not a bespoke one-off. Not touching the other 14 screens individually — they render through the same 5 pattern functions already confirmed clean, so per-screen re-verification would be checking the same code path repeatedly, not new risk.

(Orchestration's Settings tag turned out to be wrong — see "Orchestration was mis-tagged Settings" above, caught the same day by inspection rather than by this pass. The design-roughness check above still stands for what it actually looked at: Orchestration's *content* — sectioned controls, clear labels — was fine, it was the pattern classification and missing team-list/Run/Members content that were wrong.)

That leaves the two long-open items below actually resolved instead of just tracked.

## New screen: Workflows (2026-09-04, design-only)

Roadmap Phase 129 ("Missions → Workflows") shipped its rename in real code first this round — full-stack, not the presentation-layer-only scoping the roadmap entry originally described (see `docs/roadmap.md` Phase 129's 2026-09-03 update for why that changed) — plus a new `WorkflowSchedulerService` that advances `Planning`/`Running` workflows on its own, without a human or agent explicitly asking. This entry is the design-only follow-up: a dedicated **Workflows** screen so there's somewhere to actually see that happening, mocked here first per this repo's usual process — no `src/` changes yet.

**Nav placement:** under Agents, alongside Orchestration (`agentlib → orchestration → workflows`) — same substrate, same group. Pattern: Browse, same shell as every other list screen in that group.

**List pane:** goal (truncated), a status badge, and a relative timestamp + owner — three sample rows covering `Running`, `Awaiting human`, and `Completed` so the badge palette is visible in one screen. New `.badge.b-fail` CSS rule added (using the existing `--fail` token, same recipe as `.b-ok`/`.b-warn`) for a future `Failed` state — not used by the three samples shown, but the real `WorkflowStatus` enum has it and the badge needed to exist before real code reaches for it.

**Detail pane** (`workflowDetailHTML`): goal in full, status badge, a **Plan** section (numbered steps with intent/expected-outcome/tier, straight from `plan_json`'s shape), an **Event journal** (timestamp + event type, exactly what `/workflow events` already returns as text — rendered as a list here), and actions that adapt to status: `Run now` when idle, `Resume` when `Awaiting human`, both hidden once terminal (`Completed`/`Failed`/`Cancelled`) since there's nothing left to run; `Cancel` hidden once terminal for the same reason; `Export` always available. This mirrors Orchestration's own "richer than a generic Browse detail" shape (multiple sections instead of one key/value block) — not a new pattern, same reasoning as why Orchestration's detail pane already looks like this.

**Copy note on the Run button:** now that the scheduler exists, a manual "Run" is a *force it now* / *resume from a pause* action, not the only way anything happens — the note on the screen says this explicitly so it doesn't read as a regression when someone notices workflows moving without being clicked.

**Also fixed while in this file:** two mock strings still said "mission" (Chat's welcome subtitle and one suggestion tile) — stale now that the real code shipped as "workflow" this round. Dashboard's and Command Center's stat tiles (`My missions` / `Missions`) had the same staleness, same fix.

Not modeled here, deliberately (same reasoning as Orchestration's "New Team"/"Add Member" forms): the "New Workflow" creation form. It's a transient interaction state, not a distinct screen.

Verified in Chrome (list renders all three sample rows and badge colors correctly; detail pane renders goal/plan/journal for the `Running` sample) and via direct console evaluation of `workflowDetailHTML()` against the `Awaiting human` and `Completed` samples (button visibility confirmed correct for both) — the mock's `sel` is always `items[0]`, same static-first-item limitation Orchestration's mock already has, so the other two states aren't reachable by clicking, only by calling the render function directly. `web.html`/`desktop.html` diff-checked: the added `S.workflows` block and `workflowDetailHTML` function are byte-identical between the two files.

**Shipped to real code (2026-09-04):** `Workflows.razor` (Web) and `WorkflowsView.axaml`/`WorkflowsViewModel.cs` (Desktop), nav-wired into `AgentsPanel.razor`/`AgentsPanelView.axaml` and `MainWindow.axaml`'s DataTemplate registry, matching the mock's shape — goal, status badge, plan steps parsed from `plan_json`, event journal, and status-adaptive actions (Run now/Resume, Cancel, Export — all hidden once terminal). Both platforms call `IWorkflowStore`/`IWorkflowExecutor`/`WorkflowExportService` directly (in-process DI), the same pattern `Orchestration.razor`/`OrchestrationViewModel.cs` already use — no new backend surface needed. Reused `CommandCenter`'s existing `.cc-status`/`.cc-status-*` badge classes on Web instead of inventing new CSS (added one line extending `.cc-status-completed` to the green/pass treatment, since no rule previously existed for that state).

Caught two real bugs during implementation, unrelated to the page itself but surfaced by working through the code: `WorkflowExportService`'s doc comment and `PrivacyRoutes.cs`'s actual route mapping both still referenced `/v1/missions/...` — the export doc comment was cosmetic, but the `PrivacyRoutes.cs` one was a live orphaned endpoint (`PATCH /v1/missions/{id}/privacy` instead of `/v1/workflows/{id}/privacy`) left over from the rename. Both fixed.

Verified live end-to-end on Web in Chrome: created a real workflow, confirmed it appears in the list with the correct status badge, confirmed the detail pane renders goal/empty-plan/event-journal correctly, cancelled it and confirmed the status transition, the event-journal append, and the action buttons correctly disappearing once terminal. Desktop builds clean (0 errors, no new warnings) and mirrors Web's exact binding shape, but live screenshot verification wasn't completed — the window was covered by what appeared to be an active screen-share on the user's machine, and capturing that screen region risked grabbing meeting content, so verification stopped there rather than risk it.

## Conversation folders (2026-10-02, design-only)

Roadmap Phase 133. Mocked here first per this folder's usual process — no `src/` changes yet.

**Where it lives:** the Chat screen's rail panel, the chat header, and a Move dialog. The rail panel is part of the existing **Conversation** pattern, so this adds no new pattern and the screen count stays at 23.

**Rail panel** (`sessionTreeHTML`): the flat "Recent" list becomes a folder tree.
- **Top bar:** search, plus a New-folder button beside it.
- **Folders section:** each folder row has an expand chevron, a folder icon, its name, and a count of everything in it including subfolders.
- **Unfiled section:** conversations that aren't in any folder.
- **Conversation rows:** title, plus a muted label line *derived from live links* — `Agent · proposal-writer`, `Swarm · 1 run`, `● Workflow · Running`, `Webhook · slack`. Nothing about a conversation's "type" is stored, because a chat can gain or lose those links at any time. Plain chats show no label line.
- **Nesting:** each level indents 16px (via a `--d` depth variable). The sample goes three levels deep (Client A › Proposals › conversation); the real limit is 5.

**Folder "⋯" menu** (toggle: *Folder menu*): New subfolder, Rename, Move to…, Delete folder. The delete item carries the rule in plain words: "Conversations and subfolders inside move up to 'Client A'. No conversation is ever deleted." The menu is attached to the rail rather than the scrolling list, so the list can't clip it, and it opens upward when there's no room below the row. In real code it's a popup layer.

**Chat header** (`chatHeadHTML`, thread state only): where the conversation is filed (`Client A › Proposals › Proposal draft v2`), its link labels as badges (names keep their own case), and a Move button, so a conversation can be filed from inside it.

**Move dialog** (toggle: *Move dialog*): a folder-tree picker. Unfiled is at the top, the current folder is marked, and the chosen destination is highlighted. It has an inline New folder button. The scrim covers the whole app window, not just the chat column. The dialog notes that moving never changes a conversation's links to its agent, workflow or runs.

**New CSS:** `.sfbar`, `.sfrow` (+ `.tw/.fi/.dt/.tx/.nm/.mt/.ct/.more`), `.sfmenu`, `.chead`, `.sfscrim`, `.sfdlg`. All of them use existing tokens. Every control height lands on the documented scale (24, 32, 34, 44px).

**New icons:** `folder`, `folderPlus`, `dots`, `pencil` and `trash`. All are standard straight-line or simple-arc paths.

**Drag and drop** (toggles: *Dragging*, *Refused drop*): two states, both sending nothing to the server until a valid drop.
- **Valid drop:** "Kickoff notes" is dragged onto the Proposals folder. The target gets a brand-colored inset outline, the source row fades to 40%, and a drag preview attached to the cursor names the result: "Move to Proposals".
- **Refused drop:** the "Client A" folder is dragged onto its own subfolder Proposals. The target gets a red inset outline with `not-allowed`, and the preview gives the reason: "Can't move a folder into its own subfolder".

The same refusal treatment covers the other two rules: going past 5 levels deep, and duplicating a sibling folder's name. Like the folder menu, the preview is rendered into the rail so the scrolling list can't clip it.

**Mock state:** the old Chat-only boolean (`chatWelcome`) became a six-way `chatState` (`thread | welcome | menu | move | drag | dragno`) behind the same `#screenToggle` control.

Not modeled, deliberately (same reasoning as Orchestration's inline forms): the conversation-row "⋯" menu (Move to folder…, Rename, Make private, Delete), the hover-to-expand and auto-scroll behaviors during a drag, and inline rename. These are transient interaction states, not distinct screens.

**Verified:** rendered all six Chat states in headless Edge.
- **Thread:** checked in dark and light themes, with the tree scrolled to show Unfiled.
- **Folder menu:** fully visible after the clipping fix.
- **Move dialog:** the scrim covers the whole window.
- **Dragging / Refused drop:** the target outline and drag preview render beside the right row.
- **Parity:** `web.html`/`desktop.html` diff is still 49 lines, all chrome, with line endings ignored. `desktop.html` is CRLF and `web.html` is LF; that was already the case before this pass.

## App sidebar: collapsible groups + always-visible conversations (2026-10-05, shipped to code same day)

Roadmap Phase 135. The rail's shared panel used to show either the selected group's sub-pages or, for Chat only, the conversation tree — so folders vanished whenever you left Chat. Sub-pages now live inline in the nav, and Conversations is pinned below it on every screen. Same rail, icons, accent bar, and Admin grouping as the left-nav redesign; only where sub-pages sit changes. No new pattern.

**Expanded rail** (`railHTML`):
- **Plain links:** Dashboard, Chat and Projects.
- **Collapsible sections:** Knowledge, Agents and Admin each have a chevron (`aria-expanded`). When open, their sub-pages are indented beneath, in 30px rows with a 44px left pad. Admin keeps its Overview / Access / Safety / System labels.
- **One group open at a time.** By default it's the current page's group (`navOpen === null`). Clicking another header swaps which one is open, and clicking the open one closes it.
- **No nav scrollbar (option 2, chosen 2026-10-05):** the nav takes exactly the height its open group needs.
- **Conversations section:** below a divider, with a "Conversations" heading, search, New folder, and the Phase 133 tree (FOLDERS / UNFILED). It fills the rest of the rail with its own scroll, down to a 160px minimum.
- **Compact rows:** the expanded nav uses 36px group rows and 30px sub-page rows (Admin's labels tightened), so a fully open Admin plus Conversations fits a maximized 1080p window with no rail scroll. Measured: the rail never overflows at that size, and Conversations get 204px with Admin open, 384px with Knowledge, 480px with Agents and 576px with Chat or Dashboard.
- **Short windows:** only when even 160px won't fit does the rail's middle (`.railbody`) scroll as one; the account footer stays pinned. The current page scrolls into view after each render.
- **Earlier version:** this replaced a first pass that capped the nav at 52% and scrolled it separately, which meant two stacked scrollbars and hid part of the open group.
- **Highlighting:** the open conversation is highlighted only on the Chat screen.
- **Unchanged:** the folder ⋯ menu, drag-and-drop and Move dialog states all still work from the new location.

**Collapsed rail** (new *Flyout* toggle beside *Collapse rail*; turning it on collapses the rail):
- **Flyout:** an icon-only rail opens a flyout (`flyoutHTML`, `role="menu"`) beside the group's icon, listing that group's sub-pages with the current one highlighted. In the real app it opens on hover *or* click/Enter/Space and closes on Esc — never hover-only.
- **Chat icon:** its flyout lists the 5 most recent conversations, then "Show all conversations", which expands the rail.
- **Conversations while collapsed:** hidden.

**New mock toggle:** *Maximized* makes the app frame 1,040px tall, roughly a maximized 1080p window, instead of the usual 700px, so the option 2 layout can be checked at full size.

**New CSS:** `.railbody`, `.nav .gchev`, `.sub.in`, `.sgl.in`, `.cvhead`, `.nav.flyopen`, `.flyout` (+ `.fh/.fsep/.fall`). All of them use existing tokens. Row heights are 32px and 34px, both on the documented scale.

**Not modeled:**
- **Real interaction behaviour:** hover timing and keyboard navigation inside a flyout.
- **Width-based fallbacks:** narrow-window behaviour.

**Verified:** rendered in headless Edge.
- **Knowledge / Skills, expanded:** the section is open with Skills highlighted, and Conversations sits below.
- **Admin / Users, expanded:** checked at the 700px frame, where the rail middle scrolls, and with *Maximized*, where all of Admin is shown with no nav scroll and Conversations get the remaining space.
- **Knowledge / Skills, maximized:** Conversations get most of the rail.
- **Collapsed with flyout:** checked on both Skills and Chat.
- **Parity:** `web.html`/`desktop.html` diff is still 49 chrome-only lines, with line endings ignored.

## Icon vocabulary: Lucide everywhere (2026-10-05, design-only)

Roadmap Phase 136. The mocks already had no emoji, apart from one status dot, which stays because it's a text bullet. The emoji live in the real app (about 120 occurrences, counting HTML entities and `\u` escapes). So this pass defines the **vocabulary** that replaces them, and moves the mocks onto it.

**Icon map:** the mock's `I` map (22 hand-copied SVGs) is replaced by `ICONS`, the 53 shared `SovrantIcon` names with the **exact Lucide markup** Web will render. That markup was extracted from `Blazicons.Lucide` 3.0.8 itself. `I` keeps its short keys as aliases, so no screen code changed.

**Visible changes from swapping in real Lucide glyphs:**
- **Book:** Knowledge's book becomes `BookOpen`.
- **Chat bubble:** Chat's bubble becomes the current `MessageCircle`.
- **Agents:** the hand-drawn robot becomes `Bot`.
- **Projects:** becomes `FolderKanban`, so it no longer looks like a conversation folder.
- **Team modes:** sequential and parallel become `ListOrdered` and `Columns3`.
- **Shared glyphs:** send, attach, package, refresh and warning use Lucide's current paths.

**New panel, "Icon vocabulary — Phase 136"** (below "The five patterns"):
- **The names, by group:** every name grouped as Navigation, Actions, Objects and Status, with its glyph, the Lucide glyph behind it, and what it replaces.
- **Sizes:** 14 inline, 16 buttons and rows, 19 nav, and 24+ for empty states.
- **Accessibility:** every icon-only button keeps a label.

**Top bar:** the context chips now show `workspace` / `projects` / `integrations` icons, in the spots where the app shows 🏢 📁 🔌 today.

**Per-surface glyph names:** the Web and Desktop packages bundle different Lucide releases. Desktop's newer release renamed `Trash2` → `Trash` and `Building2` → `Building`. So the vocabulary stores a glyph per surface when the names differ: `delete` is `Trash2` on Web and `Trash` on Desktop, which is the same drawing, checked by rendering both. All 53 names were checked to exist in both packages (1,754 Web glyphs, 1,866 Desktop glyphs).

**Brands: category icons (decided 2026-10-05).** Lucide ships no brand logos, but the app shows about 30 brands (model providers, integrations) as emoji. Each brand now shows the Lucide icon for its kind next to its name: `provider-cloud`, `provider-local`, or `integration-automation` / `platform` / `database` / `search` / `dxp`. This holds until official, licensed brand logos are added. Initials monograms were mocked and rejected, because brands collide: Slack, Stripe, Supabase, Snowflake and Sitecore would all be "S", and Groq and Google would both be "G". As more APIs and integrations arrive, collisions only increase.

**Not modeled:**
- **Real-app-only screens:** screens that exist only in the real app (setup wizard, tool-approval prompts, document cards, integration catalog). The panel's "replaces" column covers them.
- **Out of scope:** the eval/verification report glyphs (✓ ✗ ⊘ in CLI and markdown output) and the OAuth callback pages. They're text output, not UI chrome.
- **Dead code:** `GovernancePanel` (Web) and `GovernancePanelView` (Desktop) still hold emoji. They're unused, and will be deleted rather than migrated.

**Verified:** rendered in headless Edge, on both mocks:
- **Panel:** 53 vocabulary cells and 29 brand chips, with no empty glyphs. Both brand modes checked.
- **Screens:** Orchestration, Chat and the top bar on Skills.
- **Parity:** the `web.html`/`desktop.html` diff is still 49 chrome-only lines, with line endings ignored.

## Chat bubbles + icon Send/Stop (2026-10-05, shipped to code same day)

Roadmap Phase 137. The Thread state already had right-aligned brand bubbles, flat assistant messages and an icon Send; this pass fills the gaps the real apps need before they adopt it.

**Streaming state:** a new *Streaming* toggle on the Chat screen.
- A second exchange is mid-reply: a running work strip (amber dot), and the reply text ending in a blinking brand caret.
- The composer input is disabled ("Generating a reply…").
- **The brand Send button becomes Stop in the same spot:** the `stop` icon, `title`/`aria-label` "Stop generating (Esc)". Its neutral, ChatGPT-style alternative was rejected (see the roadmap).

**Assistant meta line:** under each assistant reply, one small muted line, *model · elapsed · Copy*. It replaces the real apps' per-message name row.

**Centred 760px column:**
- `.msgs` and `.composer` use `padding-inline: max(22px, calc((100% - 760px) / 2))`, so the thread and the composer box share one centred column, capped at 760px.
- Before, only each message was capped, so on wide windows user bubbles sat at the far right edge.
- Send and Stop also gained their labels in the idle state ("Send message (Enter)").

**Kept:** avatars on both sides (initials gradient for the user, a neutral chat-icon tile for the assistant).

**Not built:** the composer's attach and "+" buttons stay in the mock but aren't part of Phase 137 (non-goal).

**Verified:** rendered in headless Edge, on both mocks.
- **Thread and Streaming:** the message column and composer box line up (727–1487px at the default frame). The Stop button, caret and meta line render.
- **Wide viewport:** the composer box is exactly 760px, with equal margins.
- **Parity:** the `web.html`/`desktop.html` diff is still 49 chrome-only lines.

## Welcome & first-run onboarding (2026-10-05, shipped to code same day)

Roadmap Phase 140. It takes Rahul Singh's first-run login (his issue #27) and his welcome polish (#28) further: one first-run journey, and a welcome that uses the whole window.

**Login — four states** (*Sign in / First run / Approval / Working* toggles on the Login screen):
- **First run:** no accounts exist yet. The subtitle reads "Welcome! Let's set up your server". A brand-tinted note explains that the first account becomes the **administrator** (registration, approvals, providers, workspaces). The password placeholder is "Choose a password", and the only button is **Create administrator account**.
- **Working:** the fields and button are disabled, with a spinner and "Creating your administrator account…".
- **Approval:** success shown in the success style, not the error style ("Account created. An administrator must approve it…"), plus the "New accounts need administrator approval" note under Create account.
- **Rule kept:** wordmark only, no logo mark.

**Welcome page — new screen** (index → Entry → Welcome; *Admin / Member* toggles). It's a full-window, one-time takeover after a user's first sign-in, with no rail; on first run it comes after provider setup.
- **Header:** a "SOVRANT" eyebrow, "Welcome to Sovrant, <name>" (32px), and the tagline *"Your private AI workspace. Bring any model, keep your data, and stay in control of what your agents can do."*
- **Info bubbles:** a 4×2 grid, each with an icon tile, title, two-line description and an "Open … →" link. The areas are Chat with any model · Agents · Teams & Swarms · Workflows · Knowledge · Integrations · Trust Boundary & Governance · Workspaces & admin. **For members** the last two become *Private by default* and *Projects*.
- **Get started checklist:** a progress bar, "n of m done", rows with a check circle, a subtitle and an action link.
  - *Admin:* connect a provider ✓ · enable providers for a workspace · invite your team · connect an integration · create your first agent.
  - *Member:* pick a model ✓ · first conversation · try an agent · explore Knowledge.
  - Ticks come from real state in the app; the mock shows one done.
- **Footer:** **Start chatting** (primary), "Skip for now", and "Reopen any time from Dashboard → Show welcome". The Dashboard header gains a **Show welcome** button.

**Chat welcome — bigger** (Chat → *Welcome*):
- **Header:** 72px mark tile with a soft brand glow, 28px title, and a new subtitle ("Chat with any model, or put agents, teams and workflows to work…").
- **Suggestions:** a 3-column grid, up to 920px wide, with the Phase 136 icon names (team, swarm, workflow, orchestration, integrations).
- **Capabilities strip:** a "What Sovrant can do" strip of six cards (Agents · Teams & Swarms · Workflows · Knowledge · Integrations · Trust Boundary) with a **Show welcome →** link.
- **Short windows:** the area scrolls (`justify-content: safe center`), so the mark is never clipped; on a maximized window it fills the main area.

**Patterns table:** Entry is now *Login and Welcome*, 2 screens.

**To check at build time:** the member bubble *Private by default* claims conversations are private unless shared, and that sensitive data is redacted before reaching a model. Confirm both against the real defaults (session privacy, Trust Boundary sanitizer) before shipping that copy.

**Updated at build time (2026-10-05):**
- **Admin-only areas:** Integrations, Trust Boundary / Governance and Workspaces are admin-only pages, so members now see *Integrations* and *Privacy & governance* described with "Managed by your admin" and **no link** (`.wb.managed`), plus *Projects*. The Welcome page is never a way into an admin page.
- **Privacy copy:** redaction is only mentioned when the Trust Boundary is on.
- **Correction (2026-10-06):** the 2026-10-05 note here said conversations are public by default, because the `is_private` column defaults to 0. That was wrong. Every code path that creates a conversation, agent run or workflow writes `is_private = 1`; the column default only covers rows that predate V030. The member copy is now "Your conversations are private by default. Make one Public to share it with your workspace." Public means teammates in the same workspace (Home → Activity) and admins can see it; Private means only you, and admins see a masked "(private)" row in Command Center. The same check found that the Postgres store created new conversations as public, and the SQLite → Postgres migrator dropped privacy; both are fixed.

**Verified:** rendered in headless Edge, on both mocks:
- **Login:** all four states (buttons, notes, spinner).
- **Welcome:** admin and member pages (8 bubbles; 5 / 4 checklist rows; no empty icons).
- **Chat welcome:** 6 suggestions and 6 capability cards; checked at the default and maximized sizes.
- **Dashboard:** the Show welcome button.
- **Parity:** the `web.html`/`desktop.html` diff is still 49 chrome-only lines.

## Friendly MCP connection errors (2026-10-06, shipped to code same day)

Roadmap Phase 139. A server that fails to connect is shown as Unavailable, with one plain sentence saying why and what to do, instead of stack traces in the console. Toggles on Admin → Platform Integrations: *Connected / Unreachable / Credentials*, plus *Top-bar menu*.

**Platform Integrations** (Browse; now two servers, `pixellab` and `github`):
- **List row:** an **Unavailable** badge, "0 tools", and a short reason ("Unavailable · retrying" or "Unavailable · check key"). The page subtitle reads "2 MCP servers · 1 unavailable".
- **Detail pane:** the same badge, then an alert box (`warning` icon) with the sentence and what happens next:
  - *Unreachable* (warn colour): "Couldn't reach api.pixellab.ai. Check your internet connection. Retrying automatically." Meta line "Next attempt in 52 s · attempt 2 of 3". Buttons **Retry now** (primary) and Edit.
  - *Credentials* (fail colour): "PixelLab rejected the credentials. Update the key in its settings below, then retry." Meta line "Not retried automatically: retrying can't fix a key." Buttons **Update key** (primary) and Retry.
- **Tools row:** "0 — they appear when it reconnects".
- **Connected:** unchanged (badge, details, Edit / Disconnect).

**Top bar** (every page with the context bar):
- **Integrations chip:** the summary ("1 active") gains a small `warning` icon, coloured by kind, whenever a server is unavailable.
- **Menu:** "Integrations for this chat" lists each server with its checkbox and tool count. An unavailable server is unchecked and shows the `warning` icon, with the short reason as a tooltip on hover (drawn below the row so it never leaves the window). "Manage integrations →" is the footer (admins only in code: the page is admin-only).

**Not shown, by decision:** nothing in chat; the badge and top-bar warning are enough.

**Built differently from the mock:**
- **Menu checkbox:** an unavailable server keeps its checkbox state in the top-bar menu (the mock unchecked it). The user's choice is a saved preference, and the server's tools come back by themselves when it reconnects.
- **Countdown:** "retry n of 3" counts automatic retries, so right after the first failure it reads "retry 1 of 3".

**Verified:** rendered in headless Edge on both mocks: all three states (badge, alert title, buttons, list row, chip warning), the menu (rows, tooltip), and the chip warning on Chat. Parity diff still 49 chrome-only lines; `MockVocabularyTests` pass (only existing icons: `warning`, `refresh`, `integrations`, `allow`, `dropdown`).

## Home: Dashboard + Welcome in one place (2026-10-06, shipped to code same day)

Roadmap Phase 141. The Dashboard becomes **Home**, and Phase 140's full-window Welcome retires: its content now sits below the activity, where people come back every day. Toggles on Home: *Admin / Member* and *First visit / Returning / All set*.

**Layout, top to bottom:**
- **Header:** "Welcome to Sovrant, Alex" on a user's first visit, then "Good morning, Alex"; the tagline as the subtitle. On the right, a **Get started · n of m** pill (brand tint, a small progress ring) that scrolls the page to the checklist, then Refresh. The pill disappears once everything is done.
- **Activity (unchanged):** the six stat tiles and the activity table; on a first visit, the "Nothing yet" empty state.
- **Get started:** the Phase 140 checklist, role-aware (admin 5 rows, member 4), ticked from real state. When complete it collapses to one line: a green check, "**All set** — you've finished getting started.", and **Dismiss**.
- **What Sovrant can do:** the eight info cards in an auto-fill grid. The admin-only rule is unchanged: members see *Integrations* and *Privacy & governance* as "Managed by your admin", with no link.

**Elsewhere:**
- **Nav:** "Dashboard" is now **Home** (same icon; the URL stays `/dashboard`).
- **Removed:** the Welcome screen (Entry is just Login again), the Dashboard's "Show welcome" button.
- **Chat welcome:** the strip's link now reads "See everything on Home →".

**Fixed on the way:** page-header subtitles on every screen were indented 21px, because the nav's global `.sub` rule (padding, 38px height) also matched `.ph .sub`. The header rule now resets it.

**Verified:** rendered in headless Edge, on both mocks, for admin and member in all three states: greeting, pill text, stats, empty state vs rows, checklist rows, All set line, 8 cards, managed cards (members only). The pill scrolls the app area (not the page) to the checklist; the subtitle lines up with the title on Home, Command Center and Skills. Parity diff still 49 chrome-only lines; `MockVocabularyTests` pass.

## Home tabs: Overview + Activity (2026-10-06, shipped to code same day)

Roadmap Phase 142. With real activity, Phase 141's Home pushed the guide below the fold (on a laptop you saw part of the checklist and none of the cards), and the header subtitle didn't wrap beside the pill. Home now has two tabs; it always opens on **Overview**. Toggles on Home: *Admin / Member*, *First visit / Returning / All set / Dismissed*, *Overview / Activity*, *At a glance*.

**Tabs:** an underline tab strip at the top of the page: **Overview | Activity**. Activity's right side carries "Last updated" and Refresh.

**Overview** (the guide, laid out like the chat welcome):
- **Hero:** centred greeting (26px; "Welcome to Sovrant, Alex" on the first visit) and the tagline on one line.
- **At a glance (kept at review):** a centred row of six small pills ("14 sessions", "1 agent run", "1 shared", …), each opening Activity. Review fixes: the text sat at the top of the pill (baseline alignment), so it's now centred with even padding; labels are singular for 1, and "shared (public)" became "shared". The tagline got 6px more room below it, and the page's top and bottom padding were trimmed to keep the laptop fit.
- **Get started (left) and What Sovrant can do (right), side by side;** they stack below 1100px. The checklist is the Phase 141 one with tighter rows.
- **Cards:** compact cards in a 2-column grid. Each has an icon, a title with "→", and a two-line description; the whole card is the link. Members' admin-managed cards keep "Managed by your admin" with a one-line description.
- **When done:** the checklist collapses to the "All set" line above the cards, and the cards spread to 4 columns. After Dismiss, only the cards remain.
- **No Get started pill:** the checklist is already in view.

**Activity:** the report, unchanged: a one-line description with "What are these?", the six stat tiles, and the activity table (or "Nothing yet").

**Laptop check:** the mock browser frame sized to a maximized 1366×768 browser (1366×700 including the mock's tab and address bars). All 16 Overview states (two roles, four checklist states, at a glance on and off) fit without scrolling on both mocks. The first pass overflowed by 55–100px while the checklist was in progress, which led to the compact cards.

**Changed at review (2026-10-06, after seeing it on Desktop):** there was spare room at the bottom of Overview, so the guide now uses the whole container.
- **Get started:** runs across the full width as **numbered step tiles**, one per item (5 for admins, 4 for members; 3 per row below 1100px). Each tile has a number or a green check, the title, the subtitle and its action link.
- **What Sovrant can do:** sits **below** it, **four across**, with each card's full description and its "Open … →" link (no more two-line truncation).
- **Fit:** in a 1280×800-class window everything fits. On a 1366×768 laptop, the second row of cards needs a short scroll (about 100px) while the checklist is unfinished; once it's done, everything fits.

**Changed at build time:**
- **Admin heading:** the admin checklist reads "Set up Sovrant for your team" (was first-run wording).
- **Greeting:** returning users see "Welcome back, Alex" instead of "Good morning", which was wrong for people working through the night.

**Review links:** `web.html#home&glance` (also `&member`, `&first`, `&allset`, `&dismissed`, `&activity`) opens Home in that state.

**Verified:** rendered in headless Edge on both mocks: 32 Overview combinations measured (overflow, cards visible, checklist rows, All set, managed cards), plus the Activity tab. Parity diff still 49 chrome-only lines.

## Multi-user Web: per-browser sign-in (2026-10-06, design-only, Phase 145)

Sign-in moves from one per server to one per browser, so the UI needs to show how long you stay signed in, let you sign out here or everywhere, and let admins see and end sign-ins. Three small changes, identical on both mocks.

**Login** (`#login`, toggle *Timed out* / *Revoked*, or `#expired` / `#revoked`):
- **"Keep me signed in on this browser for 30 days"** below the password. Hint: otherwise you're signed out after an hour without activity (renewed while you're active, 12 hours at most); leave it off on a shared computer. Revised 2026-10-06: the first draft said 8 hours, then 30 minutes; settled on **1 hour** until long-running work (replies, workflows) is guaranteed to finish and hand back its result after a sign-out. All three limits are env-settable. Hidden on first run (the administrator signs up first; they can choose it next time).
- Two reasons you land back on Sign in, in the warning style: **Timed out** (an hour without activity, or the 12-hour limit) and **Revoked** (an admin signed you out of this browser).

**Account menu** (rail footer, every screen; on Users toggle *Account menu* / *1-hour idle sign-in* / *Kept 30 days*, or `#users&acct` / `#users&kept`):
- The footer row (avatar, name, role) opens it: name, email and role; how long this browser stays signed in (1 hour idle, renewed while active and 12 hours at most, or kept 30 days until a date); how many browsers you're signed in on; **Sign out** and **Sign out of all browsers**. Text-only items: the icon vocabulary has no sign-out icon yet.

**Admin → Users** (`#users`):
- Each row says where the person is signed in ("Signed in on 2 browsers", "Not signed in", "Awaiting approval").
- The detail adds **Signed in on**: one row per browser (device, IP, when signed in, kept 30 days), Last active, Expires, and **Revoke**. Below it, **Sign out everywhere** and Reset password (plus Approve for pending accounts).

**Verified:** rendered in headless Edge, both mocks: login with the Revoked warning and the Remember-me box; Users with the account menu open in both lifetimes. First pass found the sign-ins table too wide for the detail pane; IP and sign-in time moved under the browser name and it fits. Parity diff still 49 chrome-only lines.

## Shared models: the personal default set (2026-10-07, design-only, Phase 145 Part B)

Members have no providers, keys or models of their own: admins configure them, and a member picks any model allowed on the workspace they're in (the pick applies to them only). Admin → Workspaces is where "allowed" is set, identical on both mocks (`#workspaces`; toggle *Default set* / *Team workspace*, or `#teamws`):

- **"All personal workspaces"** is the first row, badged *Default set*: the providers (and their models) every personal workspace gets, including new users'. It's one admin setting, editable any time; an info note says what a change does (added models appear in everyone's picker; anyone on a removed model is asked to pick another before their next message, conversations kept).
- **Team workspaces** show the same toggles for that workspace only, with a note that members' personal workspaces use the default set instead.

The member's model picker (top bar) is unchanged; it lists only what the current workspace allows.

Changed 2026-12-25: there is no **Default model**. Sovrant never picks a model for anyone, so a member with no pick, or a pick the workspace doesn't allow, sees "No model" until they choose.

**Verified:** rendered in headless Edge, both mocks, both toggles. The first render was blank (an extra bracket in the new detail function); fixed. Parity diff still 49 chrome-only lines.

## Projects, folders and navigation (2026-12-11, design-only, Phase 149)

Roadmap Phase 149. Mocked here first per this folder's usual process, identically in `web.html` and `desktop.html`; no `src/` changes yet. The screen count stays at 23: the Projects list becomes the **Project page** (still Browse, now with a tab strip) and no new pattern is added.

**Gallery + drawer** (Phase 153 - Knowledge; `galleryHTML` in both mocks; select a Knowledge screen, then use the *Drawer* and *Member view* toggles): replaces the list-and-details split on Artifacts, Code Templates, Documents, Memory, Skills and Tools, where the empty right pane wasted most of the screen and the rows read like developer output (`/adr - 1 agents - 4 tools`).

- **Header:** title, a plain count ("9 skills"), one primary action (*New skill*, admins only), Refresh.
- **Toolbar:** search, category chips with counts (All plus the screen's categories), a sort control.
- **Cards:** a tinted icon tile, the name in plain text with the slash command or kind beneath it, a two-line description saying what it is for, and small meta chips. Members see "Use in chat" on hover.
- **Drawer:** clicking a card opens a 460px drawer over the right edge (the gallery stays visible); icon, name, description, "How it works", "Used by", details, and the actions - *Use in chat*, plus *Edit* and *Copy as new* for admins. Members see "Managed by your admin" instead of edit; Tools are read-only for everyone.
- **Paging:** the gallery is paged, not endless. A pager sits under the grid - "13-24 of 44", a *Per page* choice (12 / 24 / 48, default 12), and Previous / numbered / Next buttons with the current page marked. Search and the category chips apply to the whole list, not just the visible page, and changing either returns to page 1. The counts on the chips are totals. Lists that fit one page (12 or fewer, such as Artifacts) show only "N items". The mock repeats its sample cards to fill the pages; the real lists are server-paged.
- **Memory and Artifacts** are the user's own, so they keep Open / Edit / Delete / Download and have no "managed" note.

**Composer** (Phase 149 follow-up): a floating, rounded (22px) box with no top rule, 840px wide against the 760px thread. The text area sits on top; below it everything configurable is one left cluster - **+** (attach files / add context; replaces the separate paperclip), the model chip, then the integrations chip (menu opens upward, left-aligned) - and only the round **Send** (Stop while streaming) sits on the right. Chips are borderless until hovered. The **+** opens an "Add to this chat" menu: Attach files, Agent (run as…), Skill, Knowledge (docs and memory), Tools & integrations, and a "Manage in Knowledge" link shown to admins only (managed knowledge is admin-curated today; members just use it from these pickers, and will manage their own through folders later); each row except Attach opens a picker (toggle "Add menu" in the mock). This is the in-chat picker the roadmap lists as planned.

**Sidebar** (`railHTML`, expanded rail only; the collapsed rail mirrors the expanded one - mode switch (Chat/Agents), Home, New chat (Studio), Knowledge, Admin, a divider, then Projects and Recent conversations (Agent pages and Agent sessions in Agents mode) - each with a flyout that opens on hover, click or Enter/Space; Projects' flyout lists projects with "Show all projects"):
- **No project switcher** (decided 2026-12-11, option A): the project list below is how you pick a project: clicking a project, one of its folders or one of its chats makes that project current (it scopes New chat and the Recent list), and clicking a no-project chat clears it. The only top control is a **workspace picker**, shown only to people in more than one workspace (toggle *Single workspace* hides it, and the sidebar then starts at Chat | Agents). **All conversations** is the first row of the Projects section; the Recent list below it follows the selection.
- **Chat | Agents** toggle, then *New chat* (starts in the current project) with search, then Home / Knowledge / Admin as before (one group open at a time). Projects is no longer a nav group.
- **Chat mode:** a *Projects* section; each project row has an expand chevron (its name opens the project page), a lock when Private, a count of your conversations, and a "+" and "⋯" on hover. A project's own conversations sit beneath it, with **optional per-person folders collapsed by default** (the folder holding the open conversation is open). *New project* row at the end. Below: date-grouped recents. With a project selected they are the "No project" bucket; with *All conversations* they cover everything and carry a project tag.
- **Agents mode:** the **Studio** row folds *Agents*, *Orchestration* and *Workflows* under it as a sub-menu (clicking anywhere on the row shows or hides them; they open on their own while you are on one of those pages; in the collapsed rail the icon opens them as a flyout). Below the nav is the same project and session list as Chat mode, with **agent sessions grouped by status** (Needs you, Running, Done). Agents are created from the Library page.
- **States** (toggles on Chat): Workspace picker, Project menu, Folder menu, Bulk select, Dragging (a conversation onto a folder; dropping on a project row is the same "Move to project" gesture), Refused drop (a folder onto its own subfolder), First project.

**Chat header:** `Project › Folder › Conversation`, a Team/Private project chip, and a **Shared / Private** button for the conversation's own flag (toggle *Private conversation*), then *Move*.

**Dialogs:** *New project* (name, Team or Private, "you'll be its Lead"); *Move* is a project-and-folder picker, and **moving somewhere more people can open asks first** (*Move: widens access*): it names who gains access and offers "Move and make it Private" or "Move and keep it Shared"; the flag never changes silently. *Command palette* lists every project plus container actions. *Keyboard shortcuts* sheet.

**Project page** (`#project`): header with a Team/Private badge, Lead, counts, last activity, **New conversation** and a "⋯" menu (new conversation, pin, rename, archive, delete behind a confirm that lists what will be removed; toggle *Delete confirm*, `#project&delete`). Tabs with counts: Conversations (yours plus teammates' Shared ones; All / Mine / Pinned / Archived; folder names are shown only on your own rows), Artifacts, Documents, Memory, Settings (general, **Team ↔ Private**, members, archive and delete). Only the **Lead** can switch Team ↔ Private (toggles *Lead* / *Contributor*); the switch to Private opens a **confirm step listing who keeps access** (nothing is added silently); switching back to Team is immediate.

**Workspaces** is one screen with two tabs, *Models & integrations* (the existing screen) and *Members & admin*; the top-bar dropdown is gone.

**First-project onboarding:** an empty sidebar card plus a full-pane explainer (Team vs Private, a name field, one-step create, "Skip — keep chatting without a project").

**Top bar and chat level (revised 2026-12-11):** the sidebar's New chat button and Search box are gone, and so is the compose "+". The sidebar starts with the Chat | Agents toggle, then Home, then a **New chat** nav row (Studio in Agents mode, with the Agents icon) that starts a conversation in the current project, with its `Ctrl N` hint. It uses a new icon name, **`compose`** (Lucide `SquarePen`, added to `IconNames`, the Web and Desktop maps and the mock's `VOCAB`, now 63 names). The top bar is the **workspace picker** (left, only for people in more than one workspace) followed by one wide **global search** with `/` to focus. The **model and integrations chips move to the chat or agent level**: in the chat composer (so they show in the welcome state too, with the integrations menu opening upward), and beside *Run Team* on Orchestration, *Run now* on Workflows and the Agents detail. Pages with no run or chat (Knowledge, Admin) carry neither. The Phase 139 integrations warning now shows on the composer chip; the Platform Integrations toggle is **Chat menu** and jumps to Chat.

**Keyboard** (proposed): two-key sequences starting with `G`, active only when focus isn't in a text field: `G P` switch project (opens the command palette), `G M` move, `G A` Chat ↔ Agents, `G H` Home; `/` focuses the top-bar search; `?` opens the sheet. Existing keys stay: `Ctrl+K` palette, `Ctrl+N` new conversation (now in the current project), `Ctrl+L`, `Ctrl+Shift+C`, `Esc`. No sequence uses AltGr or a browser-reserved chord; **check international layouts at build time**.

**Review links:** `web.html#chat` (also `&switcher`, `&projmenu`, `&menu`, `&bulk`, `&drag`, `&dragno`, `&empty`, `&create`, `&move`, `&movewarn`, `&palette`, `&keys`, `&all`, `&none`, `&single`, `&tall`), `#project` (`&projsettings`, `&confirm`, `&contrib`, `&private`, `&projmenu2`), `#agentsmode`, `#wsadmin`.

**Not modeled, deliberately:** hover timing, inline rename, the Archived list itself, the Owner role (Phase 151), and pin / archive / keyboard glyphs (the icon vocabulary has none; pin and archive are text for now, to be added to Phase 136's list at build time). At the default 700px frame the project list scrolls; use *Maximized* (or `&tall`) to see Projects and recents together.

**Open for review:**
- Delete project (decided 2026-12-11): it simply warns what will be removed. The mock lists artifacts, documents, memory, members and settings as deleted; conversations are shown moving to "No project" (an assumption: they belong to their authors; confirm at build time).
- The keyboard scheme above.

**Verified:** rendered in headless Edge, both mocks, all states in dark; no console errors in either mock across all deep links; `MockVocabularyTests` pass (no icon names added). Parity diff unchanged: the same chrome hunks as before.

## Settings: a page worth opening (2026-12-13, password dialog added 2026-12-24, Phase 158)

Everything a person can set for themselves, on one page of sections: Profile, Appearance, Chat defaults, Permissions, Security, About, plus *Folders Sovrant may use* and *Remembered approvals*. Every control saves as soon as it changes.

- **The password is the one exception.** It has its own dialog, because a half-typed password must never be stored. It says up front that every sign-in ends, and errors stay in the dialog. Afterwards the person signs in again with the new password.
- **Display name** is shown wherever the person's name appears. Teammates see it with the email beside it, because anyone can pick any name.
- **Roles:** the account role, then the person's role in each workspace, because it differs from one to the next. The first three workspaces show; "Show all" opens the rest (decided 2026-12-25). Not shown when connected to a server. You keep one set of settings; in a workspace's chats, max tokens and web search saved by its admin win (decided 2026-12-24), and the row says so.
- **Model** is the same picker as in the chat, so the last pick anywhere is the default for new chats.
- **Check what you ask for** (decided 2026-12-24): on, an unclear message such as a bare "test" gets a question back and no tools yet; off, it goes straight to the model.
- **Set by your admin:** max tokens and web search are shown but cannot be changed when an admin set them for the whole install.
- **Web and Desktop:** same sections. On Web, theme and motion are kept in the browser, and only admins see where the data is. Desktop keeps its Connection tab and shows the folders first.
- **Layout** (2026-12-25): two columns that stack on their own, so no card stretches to match the one beside it. Profile, Appearance, Permissions and Security on the left; Chat defaults, Code and About on the right. A narrow window shows one column in that order. The folder and approval lists span the page.
- **Review links:** `web.html#settings`, `#settings&password`, `#settings&passwordwrong`; same on `desktop.html`.

## Work from the folder and check code changes (2026-12-25, approved and built, Phase 165)

So that code follows the project's own rules and "done" means it was built and tested.

**Work from the chat's folder**
- The *working folder* is the folder marked **Save here**, or else the first folder the chat may use. With no folder set, nothing changes.
- Commands start there, searches default to it, and git status and `.sovrant/memory.md` are read from it, not from wherever the app was started. The command line keeps the current directory.

**Three kinds of folder, kept apart**

| Folder | What it holds | Where it lives |
|---|---|---|
| Project and conversation folders (virtual) | How projects and conversations are organised | Sovrant's database. Nothing on disk moves |
| Task file folders | The documents and files Sovrant makes for a task | Sovrant's own storage, on the machine that ran the task |
| Code folders | A project's source on disk, ideally a Git checkout | Where an admin (Web) or the person (Desktop) put it |

- Everything in this phase (working folder, `AGENTS.md`, checks) is about **code folders** only. Moving a conversation between virtual folders never changes which code folder it works in; moving it to another project does, because code folders belong to the project.
- A generated document goes to the task's file folder. A source file goes to the code folder.
- On screen, a disk location is always called a code folder or shown as a path, so it isn't mistaken for a Sovrant folder.
- Source control (Phase 166) applies to code folders. Task files are not committed unless the person asks for one to be saved into the code folder.

**Who sets the code folders** (decided 2026-12-25; changes Phase 161 on Web)
- **Web:** only admins control folders. They add the code folders and say who works in them. Everyone else, project Leads included, can't add, pick or change any (Phase 167).
- **Desktop:** each person sets their own, as today. An admin limit stays optional.
- A folder path belongs to the machine it is on. It is never used on another one, even when Web and Desktop share conversations; code moves between them through source control (Phase 166).

**Follow its instructions**
- `AGENTS.md` at the top of the working folder is read, or `CLAUDE.md` when there is none. Files in subfolders are not read yet. At most 32 KB; a longer file is cut and the reply says so.
- The text is guidance only. It can't allow a command or a folder, or change a setting.
- The reply's footer names the folder and the file, and opens it. **Settings > Code > Follow a folder's instructions** (on by default).

**Check code changes**
- After a reply changes source files, Sovrant has the agent build and test before it answers. The commands come from `.sovrant/verify.json`, else the instructions, else the project type.
- Every command goes through the usual command rules and approvals.
- The **Checks** card is filled from what actually ran (command and exit code), never from what the model says.
- A failure gets two tries at a fix; then the reply says what still fails. **Try again** starts another round.
- A line between the answers says what happened (*The tests failed, so I'm fixing it.*, then *The tests still fail.*), so a second answer doesn't read as a repeat. It is not kept when the chat is reopened.
- When nothing could run (declined, blocked, no command known, or file tools off), the reply says the changes were **not checked** and why.
- **Settings > Code > Check code changes** (on by default).

**Room to finish**
- A reply that works with files may use 50 rounds of actions and 15 minutes (today 20 and 5). The admin's run time limit and `SOVRANT_TURN_TIMEOUT_SECONDS` still apply.
- At the limit the reply says what is left and offers **Continue**.

**Web and Desktop** are the same. On Web this applies only where an admin turned file and shell tools on. Teams, swarms and workflows follow the folder and instructions; the Checks card is for chats.
**Not in this phase:** a list of changed files with differences and undo; running code in a sandbox (Phase 147).
**Review links:** `web.html#ckrun`, `#ckpass`, `#ckfail`, `#cknone`, `#cklimit`, `#ckinstr`; same on `desktop.html`.

## Open decisions

- **Login theme on a fresh machine — resolved.** `App.razor` hardcodes `data-theme="dark"` on the `<html>` tag before any JS runs; an explicit `data-theme` stamp always wins over `prefers-color-scheme` in CSS, so a first-time visitor never sees their actual OS preference regardless of what it is. The mock already does this correctly — `web.html`/`desktop.html` never stamp `data-theme` until the viewer explicitly picks Light/Dark, so `@media (prefers-color-scheme)` decides on first paint. **Decision: match the mock — stop hardcoding `data-theme="dark"` in `App.razor`; leave it unset until `localStorage` has a stored choice.** Not implemented yet (design-only pass); real fix is a one-line removal in `App.razor` plus the equivalent JS-sets-before-first-paint check already in place for the stored-preference case.

- **Control height scale — documented, not unified.** Flagged early in this pass as ad hoc (9 distinct heights: 22/26/28/29/30/32/34/36/38/40/44px). Audited every real height in `web.html`'s CSS (excluding the browser-chrome mockup frame, which isn't product UI) and it's looser than ideal but not random — it clusters into three real tiers:
  - **28–32px** — compact/icon-only controls: `.chip` (28), `.av` avatar (29), `.ib` icon button (30), `.send` composer action (32), `.ctog` rail toggle (26, deliberately smaller — floats half-off the rail edge)
  - **34–36px** — standard controls: `.btn` secondary button, `.inpb` settings input, `.idx` index row (34), `.search` (36)
  - **40–44px** — primary/high-traffic controls: `.nav` rail row, `.li` login input (40), `.frow` footer row, `.lbtn` login primary button (44)

  Not forcing a mass rewrite to 3 exact values — every current height was visually tuned for its specific control, and normalizing ~15 CSS rules with no way to re-verify each one visually within this pass is a real regression risk for a cosmetic-only win. **Standard going forward: new controls should land on 28, 32, 34, 36, 40, or 44px** — one of the six values already in use — rather than introduce a 7th.

## Already shipped from this work

- Chat bubbles + icon Send/Stop (Phase 137) on Web (`ChatMessage.razor`, `Chat.razor`) and Desktop (`ChatView.axaml`). Matches the Thread and Streaming states, including avatars, the meta line, the 760px column, and brand Stop in Send's spot. One known gap: the runtime still delivers reply text per model call rather than live (see roadmap Phase 137 build notes), so the streaming caret is rarely visible.

- Lucide icons (Phase 136): `SovrantIcon` on Web (`Components/Shared/SovrantIcon.razor`, `Services/SovrantIcons`) and Desktop (`Controls/SovrantIcon`), sharing `Sovrant.Api.Ui.IconNames`. The mock's `VOCAB` grew to 62 names as the code turned up more hand-drawn icons and glyph characters (`team`, `brand`, `rail-collapse` / `rail-expand`, `stop`, `dropdown`, `back`, `sort-asc` / `sort-desc`). `Sovrant.Ui.Tests` keeps the mock, `IconNames` and the Desktop map in step.

- The app sidebar (Phase 135): collapsible nav groups plus an always-visible Conversations section in the expanded rail, and flyouts in the collapsed rail, on Web (`AppNav.razor`, `RailNav.razor`, `AppNavModel`) and Desktop (`AppNavViewModel`, `MainWindow.axaml`). It matches the mock's option 2 sizing and compact rows.

- The left-nav redesign (commit `7970ca3`): collapsible rail, real line icons replacing emoji, left accent bar for the active item, Admin's nine destinations grouped under Overview / Access / Safety / System.
- Web's `.rail-icon` dropped 42px → 40px to match Desktop, closing the one real parity gap.


### Phase 153 follow-up – Edit provider (mock, 2026-12-13)
- Providers had Add and Remove but no way to change a configured one. Clicking a provider card now opens the drawer as an **edit form**: *Name*, *Address* (base URL, for a proxy or self-hosted endpoint) and the *Available in* switches (team workspaces plus the personal-workspaces default set).
- **An explicit form, not auto-save** (decided 2026-12-13 after review: a form with no Save looked unfinished): the footer is *Save*, *Cancel* and *Test* on the left and *Delete* alone at the far right (14px between buttons, so the destructive one can't be hit by mistake). This is the one exception to "every setting saves immediately", because the form holds an address and a secret and a half-typed value must never be stored.
- **The API key is never shown** (a "saved" marker only); *Replace key* reveals an empty field that is stored only on *Save*. A provider whose key was rejected shows the failure on that row and a primary *Replace key*.
- **Wider drawers (proposed standard):** detail windows should use the width available instead of squeezing fields into a narrow column. The standard drawer is now 720px (was 560px) and fields that sit side by side (Name / Address) use two columns; rich items keep the 1040px tabbed panel. A fuller rule (when to go wide, when to go full width, how fields reflow) is proposed as its own item in the roadmap rather than decided here.
- Turning a workspace off stops *new* chats there from using the provider; existing conversations keep their history (to confirm at build time).

### Phase 153 – Agents and Admin (mock)
- **Gallery + drawer** now also covers Agents (role-coloured cards, tool badges, *Chat as* / *Run…*; both use only the tools on the agent's list, and a chat adds the integrations ticked in it), Orchestration (teams + starter templates), Workflows (status chips: Running / Needs you / Done), Providers (status cards; *Add provider* opens in the drawer), Workspaces and Platform/System Integrations (empty state offers *Add the first one*).
- **Users** is a table (person, role, status, signed-in, joined, "⋯" menu); a row opens the drawer, *Invite* opens an invite form.
- **Settings screens** lay sections in a responsive grid; every setting saves immediately (decided 2026-12-13: no save bar, no Unsaved changes state); Diagnostics leads with a status summary.
- **Command Center** adds a *Needs attention* panel beside the activity table.
- Mock toggles: *Drawer*, *New form*, *Member view* (Agents).

### Phase 153 (detail) and Phase 154 (sessions) – One session list, full-width tabbed detail (mock)
- **Sessions.** A chat "as an agent" and an agent run are the same object, so the rail has one list. Agent runs carry a status dot (running / needs you / done) and an agent glyph; **Recent** has All / Chats / Agent runs chips; folders and the project page (tab renamed **Sessions**) hold both kinds. Agents mode uses the **same list component** under its library pages (same header, chips, rows and date groups), opening filtered to Agent runs. (A cross-app "needs you" surface is deliberately not in the rail yet - it stays on Admin > Command Center's *Needs attention* panel until that is designed.)
- **Detail.** Rich items (Agents, Orchestration, Workflows, Workspaces, Users) open a wide drawer (about 1040px, 92% of the content area) with **tabs instead of scrolling** and an *At a glance* column; the expand button (or the *Full width* toggle) fills the whole content area; Esc closes. Simple items (skills, documents, providers) keep the compact drawer.
- **Knowledge detail** uses the same wide tabbed panel: Skills (Overview, Instructions, Used by, History), Tools (Overview, Parameters, Used by), Code Templates (Preview, Variables, Used by), Documents (Preview, Details, Used by), Memory (Content, Details), Artifacts (Preview, Versions, Details). Members get *Use in chat*; admins also get *Edit* / *Copy as new*; Memory and Artifacts are the person's own.

### Phase 154 – One session list (mock)
- **One component, every mode.** The rail's session list (project and folder tree, then Recent) is the *same function* in Chat and Agents mode; the Chat | Agents switch only changes the library pages above it (Agents mode adds Agents / Orchestration / Workflows).
- **Four kinds, one filter row:** All / Chats / Agents / Teams / Workflows. Each kind has its own icon (chat bubble, agent, team, workflow); runs add a status dot.
- **History is part of Home > Activity (merged 2026-12-13, replaces the separate History page).** Activity looks like the old History page: one row with search and the kind chips (with counts), a filter row (**Show: Mine / Everyone's public**, Status, Project, Date, plus Person in Everyone's public), then the paged table: Session (kind icon), Kind, Project, Status, Owner (Everyone's public only), Updated; one line per row, the title truncates (Cost is dropped: extra columns squeezed the title onto four lines). The six stat tiles are gone from Activity (the chip counts carry the same numbers; the *At a glance* pills on Overview remain). Your own rows have a ⋯ menu (Open, Move…, Delete); someone else's public rows are open-only. The rail link reads **All activity →** and opens Home > Activity (`#history` still works as a deep link to it). Revised the same day after review: the first version stacked tiles, a scope row, search, chips and filters, and was hard to read. Mocked in `web.html` and `desktop.html`.
- **Deleting a session always asks first (2026-12-13).** The row menu's Delete (Activity, the rail, the bulk bar) opens one small confirmation that names the conversation (or the count) and says it can't be undone. Cancel is the default; Delete is the danger button. Mocked in `web.html` and `desktop.html` (`#delsession`, `#delbulk`). Folder delete is not covered yet.
- **Shared vocabulary, not one component (decided 2026-12-13).** The rail tree, the project Sessions tab and the Activity grid are different shapes, so they are three views of one **session item model**: one kind icon set, one label set (Chat, Agent run, Team run, Swarm run, Workflow run) and one status vocabulary and dot colours, defined once per frontend.
- **Filing:** library pages (Agents, Orchestration, Workflows) show "Runs are filed in <current project>" or "No project" in the drawer footer.
- Mock state **Session list** (Chat toggle bar) collapses the project tree so the list is on screen.
- **Folders start collapsed.** Projects are collapsed when the app opens (you expand what you need) so the rail has room for Recent and history; from then on the app remembers what each person opens and closes (saved per user). Opening a conversation expands only the project and folders it lives in.

### Phase 160 – Help (approved and built 2026-12-16)
- **Where:** a **Help** nav row right below **Knowledge**, and a `?` icon in the collapsed rail. It opens a page directly (no sub-menu).
- **Home:** a search box, eight "I want to…" shortcuts, then topic cards in five groups: Basics, Agents and automation, Knowledge, Account and fixes, Running Sovrant (admins).
- **Read everything:** a second view beside *Topics*: every topic and how-to written out on one page, with a sticky list on the left that jumps to a topic. Nothing has to be opened.
- **Topic:** the topic list on the left, the article on the right: one plain sentence, then how-to cards with numbered steps, an optional tip and an *Open …* button.
- **Search** matches every word against topic names, how-to titles, steps and tips; only the results redraw, so the box keeps focus.
- **Members** do not see the admin topics; a line says those settings are managed by their admin. (The mock's rail still shows Admin in this view, as on other screens.)
- **Honest content:** *Attach files and pickers* is marked **Soon**; web-only shortcuts say so.
- **Icon:** `help` in `IconNames` and `VOCAB` (Lucide `CircleQuestionMark`).
- **Text:** `HelpContent.cs` is the source of truth; where an app's button differs (for example *Chat as* and *Launch chat*) it names its own.
- **Review links:** `web.html#help`, `#help-chat` (any topic id), `#helpall`, `#helpsearch`, `#help&member`; same on `desktop.html`.

### Phase 161 – Safe commands and files (mock, proposed 2026-12-17)
- **Words:** a **folder** is a Sovrant folder (filing). A **location** or **folder on disk** is a place on the computer. Every screen below keeps them apart.
- **Chat header:** one breadcrumb (project › folder › title) for the Sovrant folders, with a lock on the project name when it is private and the folder name opening Move. On the right: a dashed **Folders:** chip with a disk glyph (amber *Folders: ask* when nothing is allowed), the Shared/Private toggle, and a ⋯ menu holding Move, Open project and the active agent. The chip counts the folders on disk Sovrant may use in this chat, so it says Folders, not Files. Clicking it opens a popover listing the project's folders (read-only there) and the folders added for this chat, with an Add field and one sentence saying these are not Sovrant folders.
- **Three layers:** Governance holds the **admin limit** (allowed and blocked locations, a live *Try a path* checker); the project's **Settings** tab holds **Folders on disk** (the Lead edits); **Settings** holds **Folders Sovrant may use** for chats outside a project, plus **Remembered approvals** with Revoke.
- **Governance also has:** **Command rules** (built-in rules with switches, add-a-rule row, *Test a command*) and **Always-allowed commands** (admin only), with the guardrails-not-a-sandbox note.
- **Chat states:** *Folder approval* (Allow for this chat / this project / Decline, the project button disabled for non-Leads), *Outside admin limit* (blocked write, names the fix; members are told to ask their admin), *Command approval* and *Never remembered* (package install: Allow once or Decline only).
- **Save here:** one folder in a project's list (and in a person's list) carries a **Save here** badge; the others have a small *Save here* button. The chat's Folders popover starts with *New files go to ... Change*. With no folders set, the *Where to save* state asks (Choose a folder, use a suggested one, or don't save) with a tick to keep it as the project's Save here folder.
- **Web and Desktop differ here (asked for 2026-12-24).** On Web the folders are on the Sovrant server and everyone shares them, so Governance opens with the admin limit, warns while none is set, and every note says the places are on the server. On Desktop people choose their own folders: *Folders Sovrant may use* comes first in Settings, and Governance ends with **Folder limit for managed computers**, off by default. When it is on, the same rules apply as on Web. System folders are refused on both. `desktop.html#governance&fslimit` shows the limit switched on. Desktop connected to a remote server uses that server's folders, so it shows the Web wording and has no *Browse…* button, which could only show this computer. While connected, a page that still reads the app's own data says *Not available while connected*, and the message box says *The server picks the model and tools*.
- **System folders (asked for 2026-12-24):** every place a folder is chosen (project settings, personal settings, the Folders popover, *Where to save*) turns down a system folder such as `C:\Windows` or `/etc`, or a whole drive, says why, and offers a folder in Documents with *Use this folder*. The approval card never offers one: the *System folder* state shows the blocked write. This holds with no admin limit set. Only an admin can make an exception, under **System folders** in Governance; *Try a path* shows *Refused*. An exception lets the folder be chosen, it does not unblock deleting it.
- **Toggles:** *System folder chosen*, *No limit set* / *No admin limit*, *No folders set* (project and Settings), *Member view*, *Folders popover*.
- **Icon:** `disk` in `IconNames` and `VOCAB` (Lucide `HardDrive`).
- **Remembering a command:** *Allow for this chat* and *Allow for 1 hour* cover exactly the command on the card; the hour counts in all of the person's chats. *Always allow* suggests the program and its subcommand. Commands that ask every time offer only *Allow once* and *Decline*, and say why.
- **No list yet:** where nobody set folders (installs and projects from before Phase 161) the chip says *Folders: any*. Outside a project the card's second button is *Add to my folders*.
- **Review links:** `web.html#governance`, `#governance&fsopen`, `#projsettings`, `#projsettings&projnone`, `#settings`, `#settings&mynone`, `#chat&diskpop`, `#folderask`, `#savewhere`, `#folderlimit`, `#sysfolder`, `#projsettings&syspick`, `#settings&syspick`, `#diskpop&syspick`, `#savewhere&syspick`, `#approve`, `#approveno`; same on `desktop.html`.

### Admin code folders on Web – Phase 167 (mock, approved and built 2026-12-25)

Changes Phase 161 on Web only. Desktop is unchanged (`desktop.html`).

**Only admins control server folders.** Everyone else, project Leads included, has no control over them. Virtual folders for organising projects and conversations work for everyone as before.

**Where Web work goes.** Sovrant makes the folders itself, in its artifact folder system, for documents, code and anything else it creates. The only other server folders are the ones an admin adds, for working on source already on the server. Building and testing still need the file and shell tools turned on.

- **Governance > Code folders** is the one place. There is one list for the whole server, the same stored list as the Web admin limit, so an existing limit becomes the code folders. Each row shows whether the folder is a Git checkout; one without Git works, but its changes can't be shared with Desktop.
- **Who works in them:** the admin assigns folders, or folders inside them, to a project, to everyone's chats outside a project, or to one person, and marks which gets new files. Nothing assigned means only Sovrant's artifact folders are used there.
- **Everyone else sees names only.** Project Settings, Settings and the chat's Folders list show folder names with nothing to click. Admins get *Change in Governance*.
- **No folder questions in chat.** The *Allow for this chat / project* and *Where to save* cards are gone on Web. A write outside the folders is refused and says only an admin can change them. Unless the admin marked a folder for new files, new documents and code stay with the task's files.
- **Command approvals are unchanged.** They do not change which folders are used.
- **Server API:** the folder and project-setting routes refuse folder changes for everyone, admins included. Admins use Governance. People who aren't admins are told folder names, not paths.
- **Upgrade:** folder lists and folder approvals that non-admins set stop applying. The admin sees the lists under *Set by others before this change* and adds or dismisses each.
- **One writer at a time.** While a reply is changing files in a folder, a reply in another chat can read it but not change it, and says so. It names no person or chat.
- Blocked locations, system folders and command rules work as before. The *Turn the limit off* choice is gone on Web.
- **Desktop connected to a server** follows these rules.
- **Review links:** `web.html#governance`, `#governance&pick`, `#governance&stale`, `#governance&fsopen`, `#projsettings`, `#projsettings&memberview`, `#settings&memberview`, `#chat&diskpop&memberview`, `#savewhere&memberview`, `#folderlimit&memberview`, `#folderbusy`.

### Chat upgrade – Phases 152, 150, 102 and 163 (mock, approved 2026-12-25)

Six improvements from the open source UI research, for Web and Desktop. Nothing here is built. Roadmap phases hold the plan; this section holds the design rules.

**Same screen, two sets of parts.** Both apps read the same events and the same parsed content from `Sovrant.Runtime`; only the last drawing step differs.

| Part | Web | Desktop (Avalonia 12) | Shared |
|---|---|---|---|
| Formatting while a reply arrives | Markdig, drawn as HTML block by block (`ReplyHtml`) | Markdig, drawn with our own controls (`SafeMarkdownPresenter`) | `Sovrant.Rendering`: one reader, one set of safety rules, half-written marks completed the same way |
| Coloured code | `<span>`s from the shared pieces | Text runs from the shared pieces | `CodeColors` in `Sovrant.Rendering`, on TextMateSharp 3.0 (MIT); colour tokens `--k-*` |
| Diagrams | Mermaider's SVG, shown as an image | The same SVG as a picture, through Svg.Controls.Skia.Avalonia 12.0.0.12 (MIT) | `DiagramDrawer` in `Sovrant.Rendering`, on Mermaider 0.20 (MIT, .NET, no browser) |
| Charts | OxyPlot.Core 2.2 (MIT), written as SVG by the server and shown as an image | OxyPlot.Avalonia 2.2 (MIT, Avalonia 12) | One OxyPlot.Core model, built once, colours `--v1` to `--v3` |
| Tables and forms | Our existing table and form controls | Our existing table and form controls | One field and validation model |
| Reading OpenUI | OpenUI.Lang.Core, if it passes review | The same | Phase 150 step 0 |
| Integration views (MCP Apps) | Sandboxed iframe | Avalonia.Controls.WebView 12 (MIT) | One host for messages and approvals |
| Regenerate, edit, versions, export | Our own | Our own | All logic in `Sovrant.Runtime` |
| AG-UI | Sovrant Server only | Sovrant Server only | `AGUI.Abstractions` + `AGUI.Formatting` 1.0 (MIT) |

Versions and licences were read from the NuGet packages on 2026-12-25; OxyPlot (trial), TextMateSharp and Mermaider (built) have been run inside Sovrant so far. Svg.Controls.Skia.Avalonia stays at 12.0.0.12 while Avalonia is 12.0: from 12.0.0.14 it brings a newer SkiaSharp, and the app fails when it draws the first diagram. Code colouring first looked at Monaco for Web and a separate TextMate package for Desktop; one shared colourer replaced both, so the same code has the same colours in both apps. Everywhere (AGPL-3.0) is an Avalonia assistant worth looking at for ideas; its code must not be copied.

**Charts work like the icons.** Icons have one list of names and one open source set, Lucide, with a package per app. Charts follow the same pattern: one chart definition and one open source family, OxyPlot, with a package per app.
- **Tried 2026-12-25** in throwaway copies of both apps: one definition drew the same column and line charts in Web and Desktop, in both themes, with our colours and values on hover.
- **Ours, not the library's:** the legend, figures and card around the chart are our own controls. On Web, OxyPlot guesses text widths too small, which cuts off its own legend and makes its hover box too narrow, so the legend, axis margins and hover box need our own sizes.
- **Difference from the mock:** OxyPlot's columns have square tops, not rounded ones.
- **Passed over:** LiveCharts2 (Avalonia 11 only, and its Blazor package needs WebAssembly), ScottPlot (its Blazor package needs WebAssembly too), ApexCharts (paid licence above a revenue limit), MatPlotLibNet (MIT and covers both, but dates from April 2026 with one author; the fallback).
- **Tables and forms:** no well-licensed library covers both apps with a matching look. Adaptive Cards comes closest, but its .NET package has a Windows licence and its Avalonia renderer targets Avalonia 11. Both apps already draw tables and have styled form controls, so those are reused.

**Live reply and finished reply (Phase 152)**
- Words are formatted as they arrive: headings, lists, tables and code never show raw `**` or `#` marks. An unfinished code block is drawn as a code block with *Writing…*; *Copy* appears when it is complete.
- Redraw at most about ten times a second, and only the last block. Scrolling up stops the page from following the reply.
- **Plan card.** A plan is a card, not a code block. Each step has one state: waiting, running, done or failed, with an icon as well as a colour. While a reply runs, the card sits above the text and the plain step line goes away.
- **Plan to approve.** *Approve and run*, *Edit steps*, *Don't run*. Approving a plan approves the plan only: commands and new folders still ask.
  - *Edit steps* turns each step into a text box with a remove button, plus *Add a step*; the button becomes *Undo changes*. The agent gets the steps as they were left.
  - While the plan waits, it sits below the text that introduces it and nothing is shown as running. *Don't run*, stopping the reply or a lost connection removes the card and nothing in it runs.
  - In Plan mode this card is the only way out of it, and Plan mode returns when the reply ends.
- **Reply cut off.** If the connection drops after words have arrived, they stay and a card offers *Try again*. A failure before the first word is retried silently, as today.
- **Under a reply:** model and time, *Copy*, *Regenerate*, *Export*. Under your own message: *Edit*. They are always visible, so they work by touch and keyboard.

**Diagrams (Phase 152)**
- A `mermaid` block becomes a drawing with *Show source*, *Copy*, *Download* (Desktop: *Save image…*) and *Open large*. It carries a text description for screen readers.
- The SVG is shown as an image, never put into the page, so nothing inside it can run. It is drawn again for the light or dark theme.
- If it can't be drawn, the source is shown with one line saying why, and *Ask for a fix*.
- **Workflows > Steps** has *List | Diagram*. The drawing comes from the saved steps and the latest run's trace, not from the model: each step says whether it is running, done (and how long it took), failed or stopped. A plan waiting for review is edited as a list. Orchestration follows the same rule later.

**Regenerate, edit and versions (Phase 152)**
- *Regenerate* offers *Try again* and *Try with another model*. *Edit* reopens your message in place.
- Nothing is overwritten. Each creates a **version**, and `‹ 2 of 2 ›` moves between them. The word is *version*, never *branch*.
- The model sees only the version on screen, and so does *Export*.
- *Try again* resends the same words, so its `‹ n of m ›` sits under the reply; versions with other words have it under your message.
- *Try with another model* is for that one reply. It lists the models of the providers you may use (Desktop: the provider you are on). Connected to a server, the server picks the model.
- Files and commands are not undone. When a reply changed something, the menu and the editor say so, and new changes ask again.

**Export (Phase 152)**
- Markdown or JSON, of the version on screen. What Sovrant did is left out unless ticked. Only the results of commands and file changes are saved with a chat, so that is what ticking adds.
- The dialog always says the file is no longer protected. Web downloads; Desktop opens *Save as…*. No share links in this phase.

**Charts, tables and forms in replies (Phase 150)**
- First set: figures, column and line charts, table, form, follow-up buttons. Anything else falls back to words.
- A chart has one axis, at most three series, a legend, values on hover, and *Show table* with the same numbers. Colours are fixed in order and were checked for colour blindness and contrast in both themes. More series than three become a table.
- **A form sends words, nothing else.** Answers go back as a message, so a form can't skip an approval. *Answer in words instead* is always there. After sending, it becomes a read-only summary with *Change*, which makes a new version.
- Forms never ask for passwords or keys. Buttons are off while the reply is still arriving.
- If a chart can't be drawn, its numbers are shown as a table with one line saying so.
- **Settings > Chat defaults > Charts and forms in replies** turns it off per person.
- **As built (charts, 2026-12-25):** the model writes an `openui` block with `BarChart`, `LineChart` or `Figures`; it is read by OpenUI.Lang.Core 1.1.0 against that list only, so nothing else can be drawn or run. Web shows OxyPlot's SVG as an image with our own hover areas over it, so OxyPlot.Blazor is not used. 
- **As built (tables, 2026-12-25):** an `openui` block with `Table` draws the same card as a chart, without a picture: headline figures, the rows, and *Copy data*. Columns that hold only numbers line up on the right. At most 12 columns; a table over 200 rows shows the first 200 and says so, while *Copy data* copies those shown. Small tables of words stay markdown.
- **As built (forms, 2026-12-25):** a form is an `openui` block with `Form`, `TextField`, `SelectField` and `CheckField` only, at most 8 fields. Its answers are sent as a message, which the chat does not show a second time because the card shows it. Half-filled forms are kept in memory, so they are lost when the app closes or the Web page is reloaded. The switch is called *Charts and forms in replies*.
- **As built (follow-up buttons, 2026-12-25):** an `openui` block with `FollowUps`, at most 3 short lines, shown only under the latest reply. A click puts the words in the message box; the person sends them. The same switch turns them off.

**Views from integrations (Phase 102, MCP Apps)**
- The first time, a card asks: *Show once*, *Always for github*, *Text only*. The text answer is always shown as well.
- The view sits in a frame Sovrant draws, naming the integration, with *Open large* and *Hide*. A line under it says who made it. The inside is the integration's own design and is not themed.
- The view can't see the chat, files or sign-in. When it wants to do something, the normal approval card appears **outside** the frame, so a view can't imitate it.
- **Governance > Integrations in chat:** *Off*, *Ask first* (default), *Always show*.
- **Web:** the view is served from a separate origin with its own rules, in an iframe with scripts allowed and same-origin off. It can't be written straight into the page, because the app's Content-Security-Policy would block its scripts and must not be loosened. **Desktop:** the WebView gets no file access, its own empty profile, and no navigation away. On Linux it needs WPE or WebKitGTK; without either, *Text only* is used and says why.
- **As built (first part, 2026-12-25):** Sovrant asks before showing, unless Governance says *Always show* or the person said *Always* for that integration. The page is served at a one-off `/view/` address with its own `sandbox` rules, which gives it an origin of its own without a second server address. A view's request to run a tool goes through the same hooks, governance, permission mode and integration trust rules as the model's calls, and is always put to the person (*Allow once* or *Deny*, nothing remembered) on a card outside the frame. Only the view's own integration's tools can be asked for, one request at a time. The model is not told, the call is not saved in the chat, and views are not saved with the chat. On Desktop, *Open large* makes the frame taller, the mouse wheel scrolls the chat unless the view is large, and the view's page is Sovrant's own wrapper around the same sandboxed frame.

**Usage charts (Phase 150, approved and built 2026-12-25)**
- A **Usage** tab on **Home** (your own chats and runs) and on **Command Center** (everyone, totals only, never anyone's chats or files).
- Figures first: estimated cost, tokens, runs, runs that succeeded, typical run time. Then one chart for each: cost, tokens (sent and received), runs (succeeded and failed), run time. Every chart has *Show table*. A *By model* table sits underneath.
- 7, 30 or 90 days. Runs are agent, team, swarm and workflow runs; stopped runs are left out of the success rate.
- **As built:** each chat turn is saved with its person in `token_usage`, so tokens and cost count from the day this shipped; earlier turns are not there. Desktop has one person, so its Command Center adds up everything on that machine. Apps connected to a Sovrant Server do not have the tab yet (Phase 146). Checked with a stand-in model only.
- Review links: `web.html#usage`, `#command&usage`, add `&nousage` for the empty state; same on `desktop.html`.

**Other apps, AG-UI (Phase 163)**
- One switch in Governance, off by default, plus the address. Web only: the setting is about Sovrant Server, and the Desktop app never accepts connections.
- No other screen changes.
- **As built (2026-12-25):** `POST /v1/ag-ui` on Sovrant Server. The thread id is the conversation, and only the newest message is taken. Turns over AG-UI ask before anything changes, whatever the server's own permission mode (Plan stays Plan). An approval, folder question or plan ends the run with an interrupt; the turn waits ten minutes, and only the same person's answer on the same thread continues it. A yes is for that once, never remembered. A question the model asks back ends with an interrupt answered by `{"answer": "…"}`. Files on the server's disk are never named by path in the events about saved files, checks and instructions. Views from integrations are not sent.

- **Toggles:** two new groups on Chat, *Replies* and *Charts, forms and views*. *Streaming* became *Live reply*.
- **Review links:** `web.html#stream`, `#reply`, `#cut`, `#planask`, `#planedit`, `#diagram`, `#diagram&source`, `#diagramfail`, `#regen`, `#editmsg`, `#versions`, `#export`, `#chart`, `#chart&astable`, `#form`, `#formdone`, `#uifail`, `#appask`, `#appview`, `#appact`, `#wfdiagram`, `#governance`, `#settings`; same on `desktop.html`.

### Phase 164 – Choice of agent engine (approved and built 2026-12-25)

Sovrant's own engine stays the default. An admin can let new chats run on Microsoft Agent Framework (MIT) instead.

- **Where:** **Governance > Agent engine**, two cards: *Sovrant* (Default) and *Microsoft Agent Framework*, which carried a Preview badge until it was checked with a real model on 2026-12-26. An admin decides for everyone, because it affects support and testing and not taste. On Desktop the one person is the admin.
- **What it covers:** chats, with or without a chosen agent. Teams, swarms and workflows stay on Sovrant's engine, and the card says so.
- **Which chats:** new ones. A chat keeps the engine it started with, so a setting change never alters a conversation half-way.
- **What must not change with the engine:** model and keys, tools, approval cards, command and folder rules, Trust Boundary, memory, history, summarising, tokens and cost. The engine calls models through Sovrant's providers and runs tools through Sovrant's tool executor, never directly.
- **In a chat:** the line under a reply names the engine only when it is not Sovrant's. Nothing else looks different.
- **Engine did not start:** the message is not sent. The card offers *Use Sovrant's engine* (the chat then stays on it) and *Try again*. Sovrant never switches engine silently.
- **Connected to a server:** the server's setting applies, and Governance is not shown, as today.
- **Same on Web and Desktop**, from one setting and one engine class in the shared runtime.
- **Review links:** `web.html#governance`, `#enginems`, `#engreply`, `#engfail`; same on `desktop.html`.

### Tool groups and the per-chat tools menu (approved and built 2026-12-26)

Today nearly every built-in tool is sent with every message: 60 tools, about 10,000 tokens in the command line. In this design a chat starts with the basic tools only, and the rest load when the work needs them. Mocks: `web.html#toolsmenu`, `#toolsload`, `#toolsoff`, and the same in `desktop.html`. In Web and Desktop. Apps connected to a server have no menu: the server applies Auto.

**Groups**

| Group | Holds | Characters today |
|---|---|---|
| Basic (always on) | Read, Write, Edit, Glob, Grep, LS, Bash, PowerShell, Verify, web search and fetch, ask, artifacts, to-do, skills, plan mode | 11,400 |
| Documents | Document tools | 6,400 |
| Code building | Code templates and validation | 5,200 |
| Code navigation | Language server tools | 2,700 |
| Agents and teams | Agent, team, swarm, workflow and coordination tools | 7,900 |
| Extras | Background tasks, sleep, REPL, notebooks, worktrees, new skills, MCP helpers, tool search | 7,700 |

Starting with the basic tools and one small loader is about 71% less than today.

**Rules**

- **Auto** (default): the model is told each group's name and one line about it, and loads a group with the loader tool. A loaded group stays for the rest of the chat.
- **On**: the group is sent from the start. **Off**: never sent or run in this chat. If the request needs it, the reply says so and offers **Turn on and continue** or **Answer without them**.
- The choice belongs to the chat and is remembered with it. A new chat starts with every group on Auto.
- **Menu:** the composer's integrations chip becomes **Tools**, and **+ → Tools & integrations** opens the same menu. Integrations stay opt-in as now.
- **Work strip:** loading a group shows as an action, so it is visible why a reply took one more step.
- **Agents:** an agent with its own tool list keeps it. Others follow the same groups, and a group that is Off in the chat stays off for agents started from it.
- Admin rules still win: a tool blocked in Governance, or off on a shared server, is not offered by any group.
- **Command line and API:** same Auto behaviour, without the menu.
- **Web and Desktop** are the same.

**Still to check:** small models may not think to load a group, so this needs real-model testing. Loading a group changes the tool list, which starts the prompt cache over once.

## Sign in through a Server (design-only, 2026-12-26)

Roadmap Phase 146 step 1. No `src/` changes yet.

Web in front of a Server looks and behaves like Web on its own. The Sign in page, "Keep me signed in", the timed-out and revoked notices, the account menu and Admin → Users with each person's sign-ins are the screens already drawn (Phase 145). What changes is who answers: the Server checks the password, and each browser is its own person.

**One new state** (Login, toggle: *No server*): "Can't reach the Sovrant server at <address>. Check that it's running, then try again." The fields are disabled and the button reads **Try again**. It is never shown as a wrong password.

**Rules**

- The first account, open registration and admin approval show the same states as Web on its own, taken from the Server.
- A person disabled or signed out on the Server is signed out of Web at their next action, and sees the Sign in page with the usual notice.
- Signing out, revoking or timing out on Web ends that browser's access to the Server too.
- If the Server goes away while someone is working, the app says so instead of closing, as it does today.
- How long a sign-in lasts is set under Admin → Users → Registration & sign-in, as now.
- Desktop is one person per app and keeps its own Server token. It only shares the *No server* state.

## Files and folders through a Server (design-only, 2026-12-26)

Roadmap Phase 146 step 2. Built: attaching files, the Files tab and the connected screens. Everything here is the same in all-in-one Web, Web in front of a Server, and Desktop, and everything Web does is a public API call.

**Attach files to a chat** (Chat, toggle: *Attached files*)

- **+ → Attach files**, or drop files on the chat. Each shows above the message box with its size, then *Uploading*, *ready*, or why it was not added. **×** removes it before sending.
- Up to 10 files a message, 25 MB each. The admin can lower the size.
- A sent message keeps its files, each with **Download**. The files belong to the chat: whoever can read the chat can read them, and deleting the chat deletes them.
- The agent reads them with a reading tool of their own, which opens nothing but this chat's files, so it works on a shared server where the file tools are off. Text, code, Markdown and CSV first. PDF and Office files use the Library's text reader (Phase 169).
- Attaching does not put a file in a code folder or the Library.

**Files in code folders** (Project page, new **Files** tab; toggles: *Files*, *not shown*, *no code folder*)

- The project's code folders, one at a time, with a path, a list and the file. **Download** a file, or the folder as a .zip.
- Read only. Code changes go through chat and source control, so there is no upload, edit or delete here.
- Hidden files and folders (`.git`, `.env` and the like) and system folders are never listed or downloaded. Links that leave the code folder are not followed.
- Who sees it: people on the project, and admins.

**Screens that only need to work while connected** (no new design)

- **Artifacts** lists and downloads what the Server saved.
- **Governance → Code folders**: admins add folders and say which projects and people use them (Phase 167). The rest of Governance waits for step 3.

**API** (all with SDK calls, docs and tests)

| For | Routes |
|---|---|
| Chat attachments | `POST`, `GET /v1/sessions/{id}/files`; `GET`, `DELETE /v1/sessions/{id}/files/{fileId}`; a message names its files in `files`, on the REST, live and AG-UI chat |
| Code folder files | `GET /v1/projects/{id}/files?folder=&path=`; `…/files/content`; `…/files/zip` |
| Admin: a person's code folders | `/v1/users/{id}/disk-folders`, beside the project routes that exist |
| Admin: all code folders and who uses them | `/v1/governance/code-folders` |
| Artifacts | the existing `/v1/artifacts` routes |

## Models and Governance through a Server (design-only, 2026-12-30)

Roadmap Phase 146 step 3. No `src/` changes yet.

Server has no API for providers, a person's model or the Governance settings, apart from code folders (step 2). This step adds them, with SDK calls, and Web in front of a Server uses them.

**No new screens.** Admin → Providers, Admin → Workspaces, the model picker, Settings and Governance look and behave as they do in Web and Desktop on their own (mocked in `web.html` and `desktop.html`, see "Shared models" above). What changes is where things are kept: on the Server. Everything below holds for Web and Desktop connected to a Server.

**Providers** (admin)

- Add, edit, delete and choose where each provider is available, as now. The Server's own provider from its environment settings is in the list with the others.
- A key is typed in Web, sent to the Server and stored there encrypted. No call returns it, to anyone. The screen shows that a key is saved and offers **Replace key**.
- **Test** and the model list run on the Server, so they answer for what the Server can reach. A local address means local to the Server.
- Web and Desktop keep no provider or key of their own while connected.

**Workspaces** (admin)

- The page lists every workspace on the Server, with *All personal workspaces* (the default set) first. Turning a provider or model on or off applies from each person's next message.

**Your model** (everyone)

- The picker lists what the workspace you are in allows. The pick is yours, and follows you to Web, Desktop, the CLI and your own code.
- Sovrant never picks a model for anyone. With no pick, or one that is no longer allowed, the app shows *No model* and the Server refuses the message and says why. "The server picks the model" goes.
- A request may name a model, as now. It must be one the person's workspace allows.

**Settings** (everyone)

- Name and chat defaults work while connected, and are kept on the Server. Theme and motion stay with the browser or device.
- The workspaces and roles list shows while connected.

**Governance** (admin)

- The whole page works while connected: agent engine, integrations in chat, other apps, level and tools, code folders with blocked locations, system folder exceptions and *Try a path*, command rules with *Test a command*, always-allowed and blocked commands, protected files and secret patterns.
- Each change is saved as it is made and applies without a restart. A save sends only what changed, so two admins editing different things keep both changes.
- What the Server's environment sets is shown as it is and can't be changed here.

**Admins on Desktop** manage the Server from Desktop as they would in Web: providers, workspaces, the whole Governance page, and users with their sign-ins. Who is an admin is what the Server says about the person signed in; anyone else doesn't see these screens.

**Artifacts on connected Desktop** (left over from step 2). The Artifacts page lists, opens and downloads what the Server saved, through the existing `/v1/artifacts` routes.

**API** (all with SDK calls, docs and tests; admin only unless it says *everyone*)

| For | Routes |
|---|---|
| Providers | `GET`, `POST /v1/providers`; `GET`, `PUT`, `DELETE /v1/providers/{id}`; `POST /v1/providers/{id}/test`; `GET /v1/providers/{id}/models` |
| What a workspace allows | `GET`, `PUT /v1/workspaces/{id}/providers`; `GET`, `PUT /v1/providers/default-set` |
| Every workspace | `GET /v1/workspaces?all=true` |
| Your model (everyone) | `GET /v1/users/me/models?workspace_id=`; `GET`, `PUT /v1/users/me/model` |
| Your name and chat defaults (everyone) | `GET`, `PATCH /v1/users/me/preferences` |
| Governance | `GET`, `PATCH /v1/governance`; `POST /v1/governance/test-command`; `POST /v1/governance/test-path` |

**Built in three parts**, each with its own pull request: providers and workspaces; then your model and Settings; then Governance.

## Agents and approvals through a Server (design-only, 2026-12-31)

Roadmap Phase 146 step 4. No `src/` changes yet. Planned for after 3.0.0, on `development` only.

This step brings the pages that still say *Not available while connected* to Web and Desktop connected to a Server, and lets every way of chatting answer what an agent asks.

**No new screens.** Each page and card looks and behaves as it does in Web and Desktop on their own. What changes is where things are kept and run: on the Server, under the Server's Governance, as the person signed in.

**Approvals and questions** (everyone)

- An agent can ask to run a command or tool, to use a folder, to follow a plan, or ask a question of its own. Today the live and AG-UI chat carry the first three, and on a Server nothing carries the question. All four now reach the person on the live chat, AG-UI and the plain chat API.
- **Plain chat API:** a caller that can answer says so with `"ask": true` on a streaming request that has a `session_id`. The stream then sends each ask with its id and waits. The caller answers on a second request and the same stream carries on.
- A caller that doesn't say so, or doesn't stream, is treated as now: what needs approval is refused and a question is told nobody can answer. Existing programs never hang.
- Only the person whose turn it is can answer it. An ask ends as *No* when the stream or connection closes, or the turn is stopped.
- Work with nobody there (webhooks, schedules, background agents after their turn) is refused as now.

**Agents, Workflows, Orchestration and History**

- **Agents:** list, create, edit and delete agent definitions, and run one directly. The Server keeps the definitions and runs them. A run asks for approvals like a chat.
- **Workflows** and **Orchestration** use the workflow, swarm and team routes the Server has, and add what those pages need that is missing.
- Runs started from either show in **History** and the sidebar, as now.

**Knowledge**

- **Library** and **Skills** use the Server's library and team skill routes. Skill scripts still run only after an admin allows them.
- **Memory** shows and edits your own, a project's and a workspace's memory on the Server, with the same rules for who sees what.

**Integrations, Trust Boundary, Diagnostics, Command Center and Home**

- **Integrations** (admin): the Server's integrations and MCP servers. A secret is typed once, stored on the Server and never returned. Signing in to a service finishes on the Server's address.
- **Trust Boundary** (admin): reads and changes the Server's settings, saving only what changed.
- **Diagnostics** and **Command Center** report on the Server. **Home** shows your own activity from the Server.

**Pages left over.** At the end, every page is opened connected. Any that still can't work is listed in the roadmap with the reason.

**API** (all with SDK calls, docs and tests; *everyone* unless it says admin)

| For | Routes |
|---|---|
| Answering an ask on the plain chat | `POST /v1/sessions/{id}/asks/{askId}` |
| Agent definitions | `GET`, `POST /v1/agents`; `GET`, `PUT`, `DELETE /v1/agents/{name}` |
| Run an agent | `POST /v1/agents/{name}/runs`, streamed like a chat; runs are read through `/v1/runs` |
| Workflows, swarms, teams | the existing routes |
| Library, skills | the existing `/v1/library`, `/v1/team-skills`, `/v1/knowledge` and session skill routes |
| Memory | `GET`, `POST`, `DELETE` under `/v1/users/me/memory` and `/v1/projects/{id}/memory`, beside the workspace routes that exist |
| Integrations (admin) | `GET`, `POST /v1/integrations`; `PUT`, `DELETE /v1/integrations/{id}`; `POST /v1/integrations/{id}/connect` |
| Trust Boundary (admin) | `GET`, `PATCH /v1/trust-boundary` |
| Diagnostics, Command Center, Home | the existing `/v1/status`, `/v1/command-center/state` and `/v1/user-dashboard/state`, filled out where a page shows more |

**Built in four parts**, each with its own pull request: approvals and questions; then agents, workflows, orchestration and history; then Library, Skills and Memory; then integrations, Trust Boundary and the reporting pages, ending with the walk through every page.

## Knowledge is the team's own material – Phase 169 (approved 2026-12-26)

Mocked in `web.html` and `desktop.html`: **Library** (toggles *Item*, *Add*, *Upload*, *Empty*, *Member view*, *Answer with sources*, *Built-ins in Help*).

**What moves.** Tools, Code Templates, Document Templates and the skills Sovrant ships leave Knowledge. Help gains **Built into Sovrant**, a read-only page with *Read* and *Use in chat*. Nothing is edited there, and the Documents fill-in form goes: documents are asked for in chat. Knowledge is **Library**, **Memory** and **Skills**. **Artifacts** is its own menu item below it.

**Skills.** The page stays and shows only the team's own, so for most teams it starts empty, with a line pointing to Help. Admins create, edit and delete them as before. Importing from a Git repository, pasting one in and adding skills to a chat are a later design (decided 2026-12-26; nothing of it is built).

**Nobody changes what Sovrant ships,** admins included. Code and document templates a team edited or added are copied into Library as team pages, so nothing is lost. A team skill that took a built-in's name or command is renamed with "-yours", and the built-in goes back to how it shipped.

**What can be added.** Documents (PDF, Word, PowerPoint, Excel, text, Markdown), pages written in Sovrant, folders (Desktop: any folder that isn't a system folder; Web: the admin's code folders), web pages (a copy, refreshed daily) and apps an admin has connected (searched live, nothing copied). Sources are read, never changed.

**Who can use an item.** Just me, one project, or the whole workspace. Every item belongs to one workspace and never shows in another. Members add their own items; project Leads and Contributors add project items; workspace Owners and Admins add team items. Viewers only read. A chat only searches what everyone who can read it may see: team items always, a project's items in that project's chats, and your own items only while the chat is Private.

**How agents use it.** Every chat, agent, team, swarm and workflow run can search the Library for what its owner may see. An agent's tool list does not remove this. Items are *When relevant* (default), *Always* (short pages, within a fixed size limit) or *Off*. Answers name their sources. Text from a source is reference material, never instructions.

**Search.** Word search (SQLite FTS5, Postgres full-text) with no extra model or key. Meaning-based search comes later. Text is taken out with PdfPig (Apache-2.0) and the Open XML SDK (MIT, already shipped). Scanned pages have no text and are shown as *Can't read*.

**Later.** Each person connecting their own accounts (today an integration signs in once for the whole installation), meaning-based search, reading scanned pages, and picking items from the chat's **+** menu.

### Library, artifacts and code folders (proposed 2026-12-26)

Ask who made it, and whether it is a project's source.

| | What it holds | Who writes it | Who sees it | Read by other chats |
|---|---|---|---|---|
| **Library** | What people give Sovrant to read | People only | Just me, a project or the workspace, as chosen | Yes, searched |
| **Artifacts** | What Sovrant makes for a task: documents, reports, data, drafts | Sovrant | Whoever can open the conversation or run that made it | No |
| **Code folders** | A project's source on disk, ideally a Git checkout | Sovrant (with approval) and people | As set today (Phase 161, Web 167) | Only chats working in that folder |

- Project and conversation folders stay virtual. They organise and hold nothing on disk.
- An artifact becomes knowledge only when a person chooses **Add to Library** (on the artifact, in the Artifacts list, a project's Artifacts tab or the chat's file card) and who can use it. That takes a copy; later changes to the artifact don't change it until it is added again.
- Source changed in a code folder is never also an artifact.
- A file attached to a chat belongs to that chat until a person adds it to the Library.
- An artifact belongs to the project of its conversation, and moves with the conversation.
- Artifacts is output, so it is its own menu item, outside Knowledge (decided 2026-12-26).

## The new Skills page – Phase 169 step 3 (approved 2026-12-30)

Built 2026-12-30, except in apps connected to a Server (they say the page isn't available there; the Server has the API).

Mocked in `web.html` and `desktop.html` under **Knowledge → Skills** (toggles *Skill*, *Add*, *Write*, *Paste*, *Upload*, *Git*, *Found*, *Update*, *Empty*, *Member view*, *In a chat*).

**The page.** The team's own skills as cards, filtered by *All*, *Team*, *This project*, *Just me*. A card shows the name, command, who can use it, where it came from, and whether it has a script or an update. It starts empty. Built-in skills stay in Help.

**Format.** The open [Agent Skills](https://agentskills.io/specification) format: a folder with a `SKILL.md` (name and description, then instructions) and optional `scripts/`, `references/` and `assets/`. Skills from other tools work as they are.

**Four ways to add one.** Write it, paste a `SKILL.md`, upload a folder or `.zip`, or import from a public Git repository over HTTPS (the repository, a folder in it, or one file).

**Importing is careful**, because published skills have carried malware:
- Nothing is run on import. The skills found are listed to read first, with a warning on any that holds a script or says to download and run something.
- The commit is pinned. A skill never updates itself; an update shows what changed and waits for a yes.
- An admin can allow only admins to import from Git.

**File checks** run on every upload and Git import, before anything is saved (toggle *Refused*). One failure refuses the whole skill and says why.
- Size limits (proposed: 5 MB as a zip, 20 MB unpacked, 100 files), counted while unpacking.
- No paths outside the skill's folder, no links, no archives inside.
- Only text, script source, pictures and PDFs, judged by content and not by name. No programs, libraries, installers or files with macros.

These checks lower the risk; they are **not a virus scanner**, and no page should say a skill is safe. *(Proposed, optional: an admin connects a scanner such as ClamAV; a flagged file, or a scanner that can't be reached, refuses the skill.)*

**Scripts are off until an admin allows them** (Eric, 2026-12-30), skill by skill, after reading them. This holds for an admin's own skill too: adding it does not allow it.
- On a shared server (Web, Server), only the server's admins see **Allow scripts**, because a script runs on the server and everyone owns their personal workspace. On Desktop, workspace Owners and Admins see it. It is the one step. Everyone else sees that the skill is waiting.
- Admins find waiting skills under *Waiting for approval*, including a member's *Just me* skill, whose files they can then read. A server admin finds them from every workspace.
- Until then Sovrant does not write the script to disk or give it to an agent.
- Once allowed, each run still asks first, in every permission mode. If nobody can answer, it does not run.
- An update that changes any of the skill's files turns its scripts off again, since a script can load them. So does an edit by someone who can't allow scripts.
- A skill's written instructions can still ask an agent to run a command. That command goes through the Governance rules like any other.

**Who can use one** follows the Library: Just me (the default for anything added), this project, or the team. Members add their own; project Leads and Contributors add project skills; workspace Owners and Admins add team skills. Team skills that exist today stay Team.

**In a chat.** **+ Skill** above the message box, or the skill's `/command`. Added skills stay as chips for that chat. The picker lists yours and the built-in ones.

**When agents use it** is set on each skill: *When added* (default) is only the chats it was added to and its command; *Also when it fits* lets an agent pick it up by its description, reading the full instructions only then.

**Connected to a Server** everything goes through the public API (Phase 146). Giving a skill to an agent definition is a later design.

## Command line: providers, models and first-run setup (approved 2026-12-30; built)

Built. In a terminal, Esc stops at a list and Ctrl+C anywhere. Choosing a provider with no model picked for it asks for one. `sovrant doctor` checks this computer only; connected to a Server it says so.

Mock: `cli.html`. Covers the provider and model gaps from the command line audit, and part of roadmap Phase 110 (`sovrant init`, `sovrant doctor`).

- **One set of settings.** The command line reads and writes the same account, provider and model settings as Desktop and Web. It keeps none of its own.
- **First run creates an account** when the computer has none, so what is set up here shows in the apps.
- **No model is ever chosen for the person.** Setup and `/model` list the provider's models and wait.
- **Same rules as the apps.** Only admins add providers; members pick among those their workspace allows.
- **`/provider` changes meaning:** it picks a provider. The health table it shows today stays in `/status`.
- **Scripts** use `sovrant provider add` with options; `init` needs a terminal.
- **Connected to a server,** the server chooses, until Phase 146 covers it.

Not covered: projects, chats and agents from the command line, and rich rendering (Phase 70).

## Voice: speak a message (approved and built, 2026-12-30)

Roadmap Phase 62, voice input. Mock: Chat → **Voice** toggles, and Governance → Voice input.

"Voice" here means speaking a message. Hearing replies read aloud is a later step and is not mocked.

**The control.** A microphone button sits just left of Send. Click to start, click again to finish (Ctrl+Shift+M does both, Esc cancels). The words are added at the cursor in the message box. They are **never sent by themselves**, so they can be checked and edited, and no tool runs because of something misheard.

**States:** listening (level bars, time, Cancel; Send is off), writing it out, words in the box, first use (admin downloads the speech model), not set up (member), and no microphone.

**Where speech becomes text.** On the computer running Sovrant, with Whisper. Desktop does it locally. Web records in the browser and sends the audio to its own Web server. The recording is kept in memory only and dropped once written out. No model provider or other company receives it. Connected to a Server, only the finished text goes to the Server.

**Rules**

- Off until an admin sets it up (Governance → Voice input). The model is downloaded once, from the whisper.cpp model list, and its checksum is checked. It comes from huggingface.co, which hands the file over from us.aws.cdn.hf.co, so a firewall must allow both. A machine without that access can have the file (`ggml-base.en.bin` or `ggml-small.en.bin`) copied into `~/.sovrant/voice/` before an admin turns voice on.
- Desktop connected to a Server: the model is on the person's own computer, so they set it up themselves from the microphone.
- A recording stops at 2 minutes.
- English first, as Phase 62 says.
- Browsers only give a page the microphone on https or localhost. On plain http the button explains this instead of failing silently.
- The command line has no voice.

**Libraries**

| Part | Choice | Licence |
|---|---|---|
| Speech to text | [Whisper.net](https://www.nuget.org/packages/Whisper.net/) (whisper.cpp), with OpenAI's Whisper weights | MIT |
| Microphone, Desktop | [ppy.SDL3-CS](https://www.nuget.org/packages/ppy.SDL3-CS), ships SDL3 for Windows, macOS and Linux | MIT (SDL3: zlib) |
| Microphone, Web | The browser's own recording, a small script of ours | none added |

Both apps hand Whisper the same 16 kHz mono audio, so one shared service serves both.

**Looked at and not chosen**

- *The browser's speech recognition* (the Phase 62 sketch). No work to add, but [Chrome sends the audio to a server by default](https://yapapp.cc/questions/does-web-speech-api-send-audio-to-google), [Firefox does not support it](https://caniuse.com/speech-recognition), and Desktop would get nothing.
- *Windows speech recognition*: Windows only.
- *A provider's transcription model* (for example [OpenRouter's](https://openrouter.ai/docs/guides/overview/multimodal/stt)): no download and likely more accurate on a small server, but the audio leaves your machines and costs money. It could be a second choice an admin turns on later.
- *SoundFlow* for the microphone: MIT, but [its maintainer is on hiatus until 2027](https://github.com/LSXPrime/SoundFlow). *PortAudioSharp2*: its NuGet page states no licence.

**Not checked yet:** speed on a CPU-only server with several people speaking; a real microphone on Windows, macOS or Linux (Linux was checked with a recorded file in place of the microphone); microphone permission on macOS, where a packaged app needs a usage description.

**Later:** read replies aloud. Web can use the browser's built-in voices. Desktop has no single built-in voice across the three systems, so that needs its own research.
