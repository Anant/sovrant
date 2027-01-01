# Sovrant Server

`Sovrant.Server` is an ASP.NET Core minimal-API HTTP server that wraps the sovrant engine and exposes an OpenAI-compatible interface. It is designed to sit behind a Node.js proxy (e.g. on Replit) so that a frontend application can stream chat responses without directly holding LLM credentials.

---

## Running the Server

```bash
# Typical
LLM_API_KEY=sk-...        \
LLM_BASE_URL=https://api.openai.com/v1 \
dotnet run --project src/Sovrant.Server
```

On first run, register an admin user via `POST /v1/auth/register` (or use the desktop/web setup wizard). All subsequent API calls authenticate with that user's `svt_*` bearer token.

The server binds to `http://127.0.0.1:5200` by default, so only this machine can reach it. Set `SOVRANT_BIND=*` for every network interface, or to one IP address, when apps connect from elsewhere (including through a container's published port).

> **Port:** Server listens on `SOVRANT_PORT` (default `5200`); the `dotnet run` launch profile uses the same port. A second instance on the same port fails with `SocketException (10048): address already in use` — stop the first one (`pkill -f Sovrant.Server` on Linux/macOS; on Windows stop the `Sovrant.Server` process, e.g. `Stop-Process -Name Sovrant.Server`, not every `dotnet` process) or give the second instance its own `SOVRANT_PORT`.

---

## Environment Variables

| Variable | Required | Default | Description |
|---|---|---|---|
| `LLM_API_KEY` | Yes | — | API key forwarded to the LLM provider. Aliases: `OPENAI_API_KEY`, `PROVIDER_API_KEY` (checked in order) |
| `LLM_BASE_URL` | No | `https://api.openai.com/v1` | LLM provider base URL. Alias: `OPENAI_BASE_URL` |
| `SOVRANT_PORT` | No | `5200` | TCP port Kestrel listens on |
| `SOVRANT_BIND` | No | `localhost` | Where Server listens: `localhost`, `*` (every interface) or one IP address |
| `PROVIDER_BASE_URL` | No | — | Enables the native messages API provider (`/v1/messages` format, e.g. Anthropic direct) |
| `PROVIDER_API_KEY` | No | — | API key for the native messages API provider |
| `OLLAMA_BASE_URL` | No | — | Enables the local Ollama provider when set (e.g. `http://localhost:11434/v1`) |
| `ROUTER_MODE` | No | `Smart` | `Smart` (latency/cost scoring) or `Fixed` (always first provider) |
| `ROUTER_STRATEGY` | No | `Balanced` | `Balanced`, `Latency`, or `Cost` |
| `AGENT_MODE` | No | `isolated` | `isolated` (process-per-agent stdio, default) or `shared` (in-process async). Controls which `IOrchestrationSystem` backend is used by team tools (`TeamCreate`, `TeamDelegate`, etc.). |
| `LLM_WEB_SEARCH` | No | `false` | Set to `true` to route through OpenAI Responses API with `web_search_preview`. No Brave/FireCrawl key required. |
| `BRAVE_API_KEY` | No | — | Enables `WebSearch` via Brave Search API |
| `FIRECRAWL_API_KEY` | No | — | Enables `WebSearch` via FireCrawl (fallback if `BRAVE_API_KEY` not set) |
| `SOVRANT_SESSION_TTL_SECONDS` | No | `3600` | Idle session TTL in seconds before automatic eviction from the in-memory pool |
| `SOVRANT_MAX_SESSIONS` | No | `500` | Maximum active sessions in the pool. LRU eviction when exceeded. |
| `SOVRANT_LOG_LEVEL` | No | `Information` | Minimum log level: `Verbose`, `Debug`, `Information`, `Warning`, `Error`, `Fatal` |
| `SOVRANT_LOG_FILE` | No | `~/.sovrant/logs/sovrant-{Date}.log` | Rolling file path pattern. Empty string disables file logging. |
| `SOVRANT_LOG_CONSOLE` | No | `true` | Write logs to stdout. Set to `false` to silence console output. |
| `SOVRANT_LOG_FORMAT` | No | `text` | `text` (human-readable) or `json` (structured) |
| `SOVRANT_RATE_LIMIT_RPM` | No | `60` | Per-session request rate limit (requests per minute). Keyed on `X-Session-Id` header or client IP. Returns `429` when exceeded. |
| `SOVRANT_DB_PATH` | No | `~/.sovrant/data/sovrant.db` | SQLite database file path. CLI and server share the same database. |
| `SOVRANT_USER_ID` | No | OS username | User identity for session ownership and audit logging |
| `SOVRANT_SESSION_JSONL` | No | `false` | Set to `true` to also write sessions to legacy JSONL files (dual-write for migration) |
| `SOVRANT_AUDIT_JSONL` | No | `false` | Set to `true` to also write audit events to legacy JSONL files (dual-write for migration) |
| `SOVRANT_UNSAFE_DONTASK` | No | `false` | Set to `true` to disable graduated tool tier enforcement in `DontAsk` mode (auto-approve all tools, including Dangerous/Escalation) |
| `SOVRANT_RUNTIME_MODE` | No | `embedded` | Controls how `Sovrant.Web` connects to the runtime. `embedded` runs the agentic loop in-process; `remote` connects to a `Sovrant.Server` instance via SignalR + REST. |
| `SOVRANT_SERVER_URL` | No | `http://localhost:5200` | Base URL of the remote `Sovrant.Server` instance. Required when `SOVRANT_RUNTIME_MODE=remote`. |
| `SOVRANT_API_TOKEN` | No | — | Bearer token Desktop and the CLI send to the remote server. Web does not read it: each person signs in with their own password. |
| `SOVRANT_COST_PROVIDER` | No | `openrouter` | Cost tracking provider. Set to `none` to disable cost tracking. |

---

## Authentication

Every request (except `GET /health`, CORS preflight `OPTIONS`, and the auth endpoints — `/v1/auth/login`, `/v1/auth/register`, `/v1/auth/use-reset-token`, `/v1/auth/registration/status`, `/v1/auth/sign-in-options`) must include:

```
Authorization: Bearer <token>
```

Tokens are **per-user** strings of the form `svt_<base64url-secret>`, issued to a specific user via `POST /v1/users/me/tokens` (self-service) or `POST /v1/users/{id}/tokens` (admin). Tokens are stored as SHA-256 hashes in the `api_tokens` table; the plaintext is returned **exactly once** at issuance and is never recoverable. `BearerTokenMiddleware` resolves the caller's `user_id` and role from the token and stamps them onto `HttpContext` for downstream ownership checks. Revoked, expired, malformed, or missing tokens return `401 Unauthorized`. Token comparison is timing-safe (`CryptographicOperations.FixedTimeEquals`).

### Admin

A request is treated as admin when the authenticating user has `users.role = 'admin'`. Admins bypass ownership scoping on session/usage routes (see below) and can manage any user via `/v1/users/{id}/*`. Non-admin callers see only their own data.

### Ownership scoping

All session-bearing endpoints — `GET /v1/sessions`, `GET /v1/sessions/{id}`, `DELETE /v1/sessions/{id}`, `GET /v1/sessions/{id}/export`, `GET/PUT /v1/sessions/{id}/config`, and `GET /v1/usage` — filter results by the caller's `user_id`. A non-admin caller attempting to read, modify, or delete another user's session receives `404 Not Found` (not `403`) so that session IDs cannot be enumerated across users. Admin callers see the full set.

Ownership is stamped at the `SqliteSessionStore` layer with `INSERT OR IGNORE` semantics: the first append to a given `session_id` records the owner in `sessions.user_id`; subsequent appends from any caller cannot overwrite it. The `POST /v1/chat/completions` path performs a pre-flight `GetOwnerAsync` check and rejects attempts to attach to an already-owned session belonging to a different user. The runtime session pool is keyed on `{session_id}##{owner_user_id}` so two concurrent users cannot race to share a pool entry.

### Database hardening

- The SQLite file is created with mode `0600` (user-only) on first initialization.
- `PRAGMA secure_delete = ON` so revoked tokens and deleted session entries do not linger in free pages.
- `ISqliteConnectionFactory.CreateReadOnlyConnection()` opens the database with `Mode=ReadOnly` and `PRAGMA query_only = ON` for read-only code paths that must not mutate state.
- Token hashes are 32 raw bytes (SHA-256) — no reversible encoding, no pepper stored alongside.

---

## Endpoints

### Health

```
GET /health
```

Unauthenticated. Returns `{"status":"ok"}`. Safe for load-balancer probes.

---

### Chat Completions — `POST /v1/chat/completions`

OpenAI-compatible. Streams by default.

**Request body**

```json
{
  "model": "gpt-4o",
  "messages": [
    { "role": "user", "content": "Hello" }
  ],
  "stream": true,
  "max_tokens": 4096,
  "session_id": "optional-session-id"
}
```

**Per-request credential headers** (optional):

```
X-LLM-Api-Key: sk-...
X-LLM-Base-Url: https://api.openai.com/v1
```

- `model` — overrides server default for this request
- `session_id` — if supplied the server resumes that session from the SQLite database
- `stream` — defaults to `false`, a single JSON response; set `true` for server-sent events. A turn that fails with no text answers `502 {"error": "..."}`
- `X-LLM-Api-Key` header — per-request LLM API key; overrides the server's global `LLM_API_KEY` for this call only. The server never logs, persists, or includes this value in error responses.
- `X-LLM-Base-Url` header — per-request LLM base URL; overrides the server's global `LLM_BASE_URL` for this call only. When combined with `X-LLM-Api-Key`, creates a request-scoped provider.
- `ask` — set `true` when the caller can answer what the agent asks. Needs `stream` and `session_id`. See below

#### Answering what the agent asks

With `"ask": true`, the stream sends a chunk whose `sovrant.event` is `ask` and then waits:

```
data: {"choices":[{"delta":{"content":""},"index":0}],"sovrant":{"event":"ask","tool_name":"Bash","ask":{"question_id":"9f…","tool_name":"Bash","input":{"command":"ls"}}}}
```

Answer on a second request, `POST /v1/sessions/{session_id}/asks/{question_id}`, and the same stream carries on. It returns `204`, or `404` when you have nothing waiting under that id. Only the person whose turn it is can answer.

| The `ask` carries | Body |
|---|---|
| nothing more, or `command` (a tool or command) | `{"decision": "AllowOnce"}` or `"Deny"`; a command also takes `AllowForChat`, `AllowForHour` and, for admins, `AlwaysAllow` |
| `folder` | `{"decision": "AllowOnce", "folder": {"choice": "AllowForChat"}}`; add `folder.folder` when it asks where to save |
| `plan` | `{"decision": "AllowOnce", "plan": {"approved": true, "steps": ["…"]}}` |
| `prompt` (the agent's own question) | `{"decision": "AllowOnce", "answer": "…"}` |

Anything left out is a no. An ask also ends as no when the stream closes. A caller that can answer is asked before anything changes, unless the conversation is set to plan only. Without `ask`, what needs approval is refused and the agent is told nobody can answer its questions.

When `X-LLM-Api-Key` is supplied, the server creates a request-scoped `OpenAiCompatProvider` using the provided credentials. Sessions are isolated by a composite key (`{session_id}::{provider_name}`) so two clients with different keys sharing the same `session_id` will not collide.

**Streaming response (SSE)**

```
data: {"id":"...","object":"chat.completion.chunk","choices":[{"delta":{"content":"Hi"},"index":0}]}

data: {"id":"...","choices":[{"delta":{},"finish_reason":"stop"}],"sovrant":{"event":"tool_use","tool_name":"Bash","tool_use_id":"tu_123","is_error":false}}

data: [DONE]
```

The `sovrant` extension field appears on tool-related chunks and carries:

| Field | Type | Description |
|---|---|---|
| `event` | string | `tool_use`, `tool_result`, `text`, `clarification`, `plan_presented`, or `step_progress` |
| `tool_name` | string? | Name of the tool being called |
| `tool_use_id` | string? | Correlates call with result |
| `is_error` | bool | Whether the tool result is an error |
| `clarification` | string? | Phase 59 — clarification question when intent is ambiguous |
| `plan_id` | string? | Phase 59 — unique plan identifier |
| `formatted_plan` | string? | Phase 59 — human-readable plan description |
| `requires_approval` | bool? | Phase 59 — whether user must approve before execution |
| `step_current` | int? | Phase 59 — current step number (1-based) |
| `step_total` | int? | Phase 59 — total steps in plan |
| `step_intent` | string? | Phase 59 — intent description for current step |
| `step_status` | string? | Phase 59 — step lifecycle status (started/completed/failed) |

**Non-streaming response**

```json
{
  "id": "chatcmpl-...",
  "object": "chat.completion",
  "choices": [{ "message": { "role": "assistant", "content": "Hi there" }, "finish_reason": "stop", "index": 0 }],
  "usage": { "prompt_tokens": 12, "completion_tokens": 4, "total_tokens": 16 }
}
```

> Token counts are now captured correctly. OpenAI sends usage in a trailing SSE chunk after `finish_reason`; the provider continues reading after `finish_reason` and emits a final `MessageDelta` with the correct `prompt_tokens` / `completion_tokens`.

---

### Config — `GET /v1/config`

Returns the current live configuration (API key is never returned).

```json
{
  "model": "gpt-4o",
  "base_url": "https://api.openai.com/v1",
  "permission_mode": "DontAsk",
  "pinned_provider": null
}
```

---

### Config — `PUT /v1/config`

Mutates configuration without restarting the server. All fields are optional.

```json
{
  "model": "gpt-4o-mini",
  "api_key": "sk-new-key",
  "base_url": "https://api.openai.com/v1",
  "permission_mode": "DontAsk",
  "provider": "openai"
}
```

Returns `200 {"updated": true}` on success, or `400 {"error": "..."}` if the provider name is unknown.

Changes are saved and survive a restart. A saved value wins over the environment and the settings file.

### Who may run a model

Server sends every turn to its own configured provider. A member's chat, webhook, workflow, swarm or team run is refused (`403`) unless their workspace allows a provider at that address. Admins are not limited.

---

### Providers (admin)

Server keeps each provider's API key encrypted and never returns it: a provider only says whether it `has_key`.

| Call | What it does |
|---|---|
| `GET /v1/providers` | Every admin's providers. |
| `POST /v1/providers` | Add one: `name`, `kind`, `base_url`, `api_key`, `team_workspace_ids`, `in_default_set`. A key is required except for Ollama and LM Studio. |
| `GET /v1/providers/{id}` | One provider. |
| `PUT /v1/providers/{id}` | Change `name`, `base_url`, `api_key`, `team_workspace_ids`, `in_default_set`. Omitted `api_key` keeps the saved one, but an address on another host needs the key again. |
| `DELETE /v1/providers/{id}` | Remove it, its key, and its place in every workspace. |
| `POST /v1/providers/{id}/test` | Try it from the Server. The saved key is only sent to the saved host. |
| `GET /v1/providers/{id}/models` | The models it offers. |
| `GET`, `PUT /v1/workspaces/{id}/providers` | The providers a workspace may use, as `provider_ids`. |
| `GET`, `PUT /v1/providers/default-set` | The same for every personal workspace. |

`GET /v1/workspaces?all=true` lists every workspace, for an admin.

### Governance

Admins only. The settings apply as soon as they are saved.

| Call | What it does |
|---|---|
| `GET /v1/governance` | The engine, integrations in chat, other apps, level, tool switches, command rules and lists, blocked locations, system folder exceptions, protected files and secret patterns. `locked` names what the environment sets; `active_approvals` counts approvals in force. |
| `PATCH /v1/governance` | Saves only what you send, with the same names. A value the server can't honour is refused with why. |
| `POST /v1/governance/test-command` | `{ "command" }`: what the command rules would do. Nothing is run. |
| `POST /v1/governance/test-path` | `{ "path" }`: what the folder rules say about a path on the server. |

Code folders and who works in them are on `/v1/governance/code-folders`.

### Your model and preferences

A turn runs on the model its caller picked, from the providers their workspace allows. Nothing is picked for anyone: with no pick, or one that is no longer allowed, the turn is refused with `403` and says why. A request may name a `model` instead, if an allowed provider has it. A caller who is nobody in particular (authentication off) keeps the server's own model.

| Call | What it does |
|---|---|
| `GET /v1/users/me/models?workspace_id=` | The providers you may use and their models. |
| `GET /v1/users/me/model` | Your pick, as `provider_id` and `model`. |
| `PUT /v1/users/me/model` | Pick one. |
| `GET`, `PATCH /v1/users/me/preferences` | `display_name`, `max_tokens`, `web_search`, `intent_check`, `reply_charts`, `follow_folder_instructions`, `check_code_changes`, as strings. `null` goes back to the default. |

Without `workspace_id`, the workspace is the one in `X-Workspace-Id`, else your personal one. A chat in a project uses the project's workspace.

### Status — `GET /v1/status`

Returns provider health, session pool state, and current settings.

```json
{
  "providers": [
    { "name": "openai", "healthy": true, "latency_ms": 142, "request_count": 50, "error_count": 1, "error_rate": "2.0%", "score": "0.91" }
  ],
  "active_model": "gpt-4o",
  "permission_mode": "DontAsk",
  "pinned_provider": null,
  "active_sessions": 3,
  "max_sessions": 500,
  "session_ttl_seconds": 3600
}
```

---

### Models — `GET /v1/models`

OpenAI-compatible model list built from known providers.

```json
{
  "object": "list",
  "data": [
    { "id": "openai", "object": "model", "created": 1700000000, "owned_by": "sovrant" }
  ]
}
```

---

### Sessions — `GET /v1/sessions`

Lists saved sessions, newest first. Non-admin callers see only sessions they own; admin callers see all sessions, or only their own with `?mine=true`. `?q=` searches what was said. Internal system sessions (workflow planner, context compactor) are never listed.

```json
{
  "sessions": [
    {
      "id": "abc123",
      "session_id": "abc123",
      "title": "Proposal draft v2",
      "updated_at": "2026-10-02T09:15:00.0000000+00:00",
      "folder_id": "fld-…",
      "agent_name": "proposal-writer",
      "is_private": false,
      "owner_user_id": "user@example.com",
      "labels": [{ "text": "Agent · proposal-writer", "is_active": false }]
    }
  ]
}
```

`id` is kept for older clients; Phase 133 added the other fields. `folder_id` is the conversation folder it's filed in (`null` = unfiled). `labels` are derived from the conversation's live links — attached agent, linked workflow and its status, swarm/team runs it launched, webhook source — never stored; `is_active` marks something running right now.

---

## Folders on Disk and Remembered Approvals

Phase 161. Which folders on the server's disk Sovrant may use. These are not the conversation folders below. Connected Web and Desktop apps use these endpoints for their folder lists, the **Folders** chip and **Remembered approvals**. Every call acts for the caller, admins included: another person's conversation, or a project the caller can't open, is `404`.

| Method and path | What it does |
|---|---|
| `GET /v1/disk-folders/check?folder=…&project_name=…` | Says whether a folder may be chosen: `{ "problem": null, "suggestion": "…" }`. `problem` is a sentence for the person; `suggestion` is a safe folder in Documents |
| `GET /v1/users/me/disk-folders` | The caller's own list, for chats outside a project |
| `GET /v1/projects/{id}/disk-folders` | A project's list, for anyone who can open it |
| `POST`, `DELETE` on either list | Adds `{ "folder": "/srv/site" }`, or removes `?folder=…` |
| `PUT` on either list | Replaces it with `{ "folders": [ … ] }` |
| `PUT …/save-here` on either list | Marks `{ "folder": … }` as the place for new files |
| `GET`, `POST`, `DELETE /v1/sessions/{id}/disk-folders` | What applies in one conversation, and folders allowed for that conversation only |
| `GET /v1/users/me/approvals` | What the caller allowed for a chat or an hour |
| `DELETE /v1/users/me/approvals/{approvalId}` | Revokes one |

A list looks like this, and every change returns the new one:

```json
{
  "owner": "Project",
  "project_id": "proj-…",
  "folders": ["/srv/site"],
  "added_for_chat": [],
  "save_here": "/srv/site",
  "asks_first": true,
  "can_edit": true,
  "admin_limit": null
}
```

A system folder, or one outside the admin limit, is refused with `400` and the reason. On a shared server only an admin gives folders; others get `403`.

### Code folders (admin)

Phase 146. An admin adds the server's code folders and says who works in them. Others get `403`.

| Method and path | What it does |
|---|---|
| `GET /v1/governance/code-folders` | `{ "folders": [ { "path", "git" } ], "use": { "projects", "everyone", "people" }, "projects": [ { "project_id", "name" } ] }` |
| `PUT /v1/governance/code-folders` | Replaces them with `{ "folders": [ "/srv/site" ], "use": { … } }`. Each entry of `use` is `{ "folders": [ … ], "new_files": null }` |
| `GET`, `PUT /v1/users/{id}/disk-folders` | One person's folders, `{ "folders": [ … ], "save_here": null }` |
| `PUT /v1/projects/{id}/disk-folders` | One project's folders, in the same shape |

A folder given to someone must be a code folder or inside one. An empty list takes the folders away.

---

## Conversation Folders

Phase 133. Folders are per user (across every workspace), nest up to 5 levels, and hold conversations only. Since Phase 149 a folder lives **inside a project** (`project_id`; `null` is the built-in "No project" bucket, which is where every earlier folder stays): names are unique per project, depth and cycles are checked within one project, and a subfolder always shares its parent's project. Every call acts on the **caller's own** tree — admins included — and another user's folder or conversation is indistinguishable from one that doesn't exist (`404`). Refusals carry a machine-readable `code`:

| Status | `code` | When |
|---|---|---|
| 400 | `invalid_name` | Name empty, longer than 100 characters, or contains control characters |
| 400 | `too_deep` | The change would put a folder below level 5 |
| 400 | `cycle` | Moving a folder into itself or one of its own subfolders |
| 400 | `wrong_project` | The parent folder, or the destination folder, belongs to a different project (Phase 149) |
| 403 | `no_access` | You can't open the project the folder is meant for (Phase 149) |
| 404 | `not_found` | Folder (or target parent) missing or not yours |
| 409 | `duplicate_name` | A folder with that name (ignoring case) already exists at that level |

### List folders — `GET /v1/session-folders`

```json
{ "folders": [{ "folder_id": "fld-…", "parent_folder_id": null, "project_id": null, "name": "Client A", "sort_order": 0, "created_at": "…", "updated_at": "…" }] }
```

### Create a folder — `POST /v1/session-folders`

```json
{ "name": "Proposals", "parent_folder_id": "fld-…", "project_id": "proj-…" }
```

Omit `parent_folder_id` (or send `null`) for a top-level folder. `project_id` (Phase 149) creates the folder inside that project — you must be able to open it (`403 no_access` otherwise); omit it for a "No project" folder, or a subfolder of its parent's project. Returns `201` with the folder.

### Rename and/or move — `PATCH /v1/session-folders/{id}`

```json
{ "name": "Bids" }
{ "parent_folder_id": "fld-…" }
{ "parent_folder_id": null }
```

`parent_folder_id` is a move only when the property is present: `null` moves the folder to the top level; absent leaves it where it is.

### Delete — `DELETE /v1/session-folders/{id}`

Returns `204`. The folder's conversations and subfolders move up to its parent in the same transaction — no conversation is ever deleted. A moved subfolder whose name clashes at the new level gets a `" (2)"`, `" (3)"`, … suffix.

### File a conversation — `PUT /v1/sessions/{id}/folder`

```json
{ "folder_id": "fld-…" }
{ "folder_id": null }
```

`null` unfiles it. Returns `204`; `404` without a `code` when the conversation isn't yours, `404` with `code: not_found` when the folder isn't. Filing a conversation into a folder also puts it in that folder's project.

### Move a conversation to a project — `PUT /v1/sessions/{id}/project`

Phase 149. Moves one of **your** conversations into a project (and optionally one of your folders in it), setting both together. It never changes the conversation's own Private flag, unless you ask.

```json
{ "project_id": "proj-…", "folder_id": "fld-…", "confirm_widening": false, "make_private": false }
```

`project_id: null` moves it to "No project"; `folder_id` must be one of your folders in that project (`400 wrong_project` otherwise). A move that would let **more people read** a Shared conversation (for example out of a Private project into a Team project) answers `409`:

```json
{ "error": "…", "code": "confirmation_required", "impact": { "widens_access": true, "new_readers": null } }
```

(`new_readers` lists the people who would gain access, or is `null` when the whole workspace would.) Resend with `confirm_widening: true` to go ahead, or `make_private: true` to set the conversation Private in the same call, which needs no confirmation. Returns `204`. Other refusals: `403 no_access` (a project you can't open), `404 not_found` (not your conversation, or no such project).

### What a move would change — `GET /v1/sessions/{id}/move-impact?project_id=…`

Returns `{ "widens_access": false, "new_readers": [] }` without changing anything. Omit `project_id` for "No project".

---

### Sessions — `GET /v1/sessions/{id}`

Returns the user/assistant message history for a session. Non-admin callers attempting to read a session they do not own receive `404 Not Found`.

```json
{
  "session_id": "abc123",
  "messages": [
    {
      "role": "user",
      "content": "Hello",
      "timestamp": "2026-04-03T12:00:00+00:00",
      "input_tokens": 5,
      "output_tokens": 0
    }
  ],
  "agent_name": null
}
```

Returns `404` if the session does not exist.

---

### Rename, or choose the agent — `PATCH /v1/sessions/{id}`

Body `{ "title": "Proposal draft v3" }`. The title can have up to 200 characters. Returns `{ "updated": true }`, or `404` when the conversation is someone else's.

`{ "agent_name": "…" }` makes a new conversation one with that agent: every message sent with this session id then follows the server's own agent of that name, its instructions and its tools. Send it before the first message. `400` means the server has no such agent, and `409` that the conversation has already started. `GET /v1/agents/templates` lists the agents.

---

### Sessions — `DELETE /v1/sessions/{id}`

Permanently deletes the session and all its entries from the database. The deletion goes through `ISessionStore.DeleteAsync` which enforces ownership at the storage layer — non-admin callers attempting to delete a session they do not own receive `404 Not Found` and the session is left untouched.

```json
{ "deleted": "abc123" }
```

Returns `404` if the session does not exist or is not visible to the caller.

---

### Files attached to a chat — `/v1/sessions/{id}/files`

Phase 146. Add a file to a chat, then send it with a message. The files belong to the chat: whoever can read the chat can read them, and deleting the chat deletes them.

| Method and path | What it does |
|---|---|
| `POST /v1/sessions/{id}/files` | Adds a file, sent as `multipart/form-data` in a field named `file`. Answers `{ "id", "name", "size", "added_at", "message_ids" }`. `413` when it is larger than the limit |
| `GET /v1/sessions/{id}/files` | `{ "files": [ … ], "max_file_bytes": … }` |
| `GET /v1/sessions/{id}/files/{fileId}` | Downloads it |
| `DELETE /v1/sessions/{id}/files/{fileId}` | Removes a file that has not been sent. `409` once it has |

To send files with a message, name their ids: `"files": ["…"]` on `POST /v1/chat/completions` (with `session_id`), `StreamTurnWithFiles` on the live connection, or `forwardedProps.files` on `/v1/ag-ui`. A chat with no message yet shows each person only the files they added.

The limit is 10 files a message and 25 MB a file. `SOVRANT_CHAT_FILE_MAX_MB` lowers the size. Files are kept under `~/.sovrant/chat-files` (`SOVRANT_CHAT_FILES_ROOT`); back it up with the database, and give every Server that shares a database the same folder.

The agent reads them with a tool of its own, `ReadAttachment`, which can open nothing but this chat's files, so it works where the file and shell tools are off. It reads text, code, Markdown, CSV, PDF, Word (`.docx`), PowerPoint (`.pptx`) and Excel (`.xlsx`) files; pictures, archives and the older Office formats can be attached and downloaded but not read.

---

### A project's files — `/v1/projects/{id}/files`

Phase 146. Look at and download the files in a project's code folders. Read only, for whoever can open the project. Everything else is `404`.

| Method and path | What it does |
|---|---|
| `GET /v1/projects/{id}/files?folder=&path=` | `{ "folders", "folder", "path", "entries": [ { "name", "is_folder", "size", "modified", "items" } ], "truncated" }`. Without `folder`, the first code folder |
| `GET /v1/projects/{id}/files/content?folder=&path=` | Downloads one file |
| `GET /v1/projects/{id}/files/zip?folder=&path=` | Downloads a folder as a .zip. `413` over 500 MB or 20,000 files |

`folder` is one of the listed code folders, and `path` is from there, with forward slashes. Hidden files and folders (`.git`, `.env` and the like), system folders, blocked locations and links that leave the code folder are never listed or downloaded. A listing holds at most 2,000 entries, and `truncated` says when there are more.

---

### Session Config — `GET /v1/sessions/{id}/config`

Returns the effective configuration for an active session (model, permission mode).

```json
{
  "model": "gpt-4o",
  "permission_mode": "dontask",
  "is_overridden": false
}
```

`is_overridden` is `true` if the session has a per-session model or permission mode override. Returns `404` if the session is not currently active in the pool.

---

### Session Config — `PUT /v1/sessions/{id}/config`

Updates per-session config overlay. All fields are optional.

```json
{
  "model": "gpt-4o-mini",
  "permission_mode": "Plan"
}
```

Returns `200 {"updated": true}` on success. Returns `404` if the session is not active.

Per-session config shadows the global defaults set via `PUT /v1/config`. Only the specified session is affected — other sessions continue using global defaults or their own overrides.

---

### Usage — `GET /v1/usage`

Returns per-session token usage. Non-admin callers see only their own sessions; admin callers see all sessions.

```json
{
  "sessions": [
    {
      "session_id": "user-123",
      "input_tokens": 1200,
      "output_tokens": 800,
      "total_tokens": 2000
    }
  ],
  "total_input_tokens": 1200,
  "total_output_tokens": 800,
  "total_tokens": 2000
}
```

Active sessions report live in-memory counters. Inactive sessions sum from persisted SQLite entries.

---

## CORS

Allowed origins (no credentials required from the proxy — the proxy injects the bearer token):

```
http://localhost
http://localhost:3000
http://localhost:5173
http://localhost:8080
http://127.0.0.1
http://127.0.0.1:3000
http://127.0.0.1:5100
http://127.0.0.1:5173
http://127.0.0.1:8080
```

Requests from any other origin are blocked by the browser. The server itself does not enforce origin on server-to-server calls.

---

## Permissions

The server defaults to `DontAsk` — tools run without interactive prompts. This is required because there is no user to prompt over an HTTP stream.

> **Phase 59 — Graduated Tool Tiers:** `DontAsk` mode no longer auto-approves all tools. Tools are classified into four tiers via `GraduatedToolTiers`:
>
> | Tier | Behavior in DontAsk | Examples |
> |---|---|---|
> | **Safe** | Auto-approve | Read, Glob, Grep, LS, WebFetch, WebSearch, Sleep, AskUserQuestion |
> | **Moderate** | Auto-approve | Write, Edit, NotebookEdit, TodoWrite, Skill, Artifact, McpProxy |
> | **Dangerous** | Require confirmation | Bash, PowerShell, REPL |
> | **Escalation** | Always show plan | Agent, TeamDelegate, Swarm, Workflow |
>
> To restore the old behavior (auto-approve everything), set `SOVRANT_UNSAFE_DONTASK=true`.

Change the permission mode live via `PUT /v1/config`:

```bash
curl -X PUT http://127.0.0.1:5200/v1/config \
  -H "Authorization: Bearer $SOVRANT_API_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"permission_mode":"BypassPermissions"}'
```

Valid values: `Default`, `AcceptEdits`, `BypassPermissions`, `DontAsk`, `Plan`

> The `EnterPlanMode` and `ExitPlanMode` tools change the permission mode for the **current session only** via `SessionConfig`, not the global config. This prevents one user entering Plan mode from affecting other sessions. Use `PUT /v1/sessions/{id}/config` for explicit per-session overrides, or `PUT /v1/config` for server-wide defaults.

---

## Trust Boundary (Phase 58)

Every LLM provider interaction is optionally wrapped by the **Sovrant Trust Boundary** — a three-stage pipeline that runs as an `ILlmProvider` decorator (`TrustBoundaryProvider`):

1. **Intent Verification** — bridges Phase 59's `IIntentGate` to catch ambiguous or harmful intent before any data is sent
2. **Ethical Harness** — Sovrant-level content policy enforcement independent of model safety (works with uncensored models)
3. **Data Sanitizer** — strips PII and corporate data from outbound prompts, restores placeholders on response

Configure via the **Settings UI** (`/trust-boundary` on Web, **Governance → Trust Boundary** on Desktop). Values persist to the `workspace_settings` table under `trustboundary.*` keys (V018 schema) and hot-reload on save through `LiveSettingsRegistry.ReloadAll()` — no restart needed (Phase 93 Bucket-B steps 3–5).

Resolution chain (env → DB → snapshot → defaults):

| Setting | DB key (`workspace_settings`) | Env override |
|---|---|---|
| Master toggle | `trustboundary.enabled` | — |
| Sanitizer enabled | `trustboundary.sanitizer.enabled` | — |
| Sanitizer mode | `trustboundary.sanitizer.mode` | — |
| Corporate domains | `trustboundary.sanitizer.corporate_domains` (JSON array) | — |
| Custom patterns | `trustboundary.sanitizer.custom_patterns` (JSON `List<CustomPattern>`) | — |
| Allow list | `trustboundary.sanitizer.allow_list` | — |
| Exempt providers | `trustboundary.sanitizer.exempt_providers` | — |
| Log redactions | `trustboundary.sanitizer.log_redactions` | — |
| Intent enabled | `trustboundary.intent.enabled` | — |
| Clarify ambiguous | `trustboundary.intent.clarify_ambiguous` | — |
| Block harmful intent | `trustboundary.intent.block_harmful` | — |

`TrustBoundaryConfig.SaveToStoreAsync` validates each value (sanitizer mode in the enum, custom regexes compile) before writing — invalid input throws `ArgumentException` instead of half-persisting. The legacy `settings.json` `trust_boundary` block still loads as a snapshot fallback so pre-Phase-93 installs keep working until the first save through the UI.

Blocked responses include `StopReason = "trust_boundary_block"` and a clear explanation of what was blocked and why. The ethical audit log records all blocks and flags for compliance reporting.

---

## Session Persistence

Sessions are stored in the SQLite database at `~/.sovrant/data/sovrant.db` (override with `SOVRANT_DB_PATH`). Session entries include full-text search via FTS5.

Pass `session_id` in the chat request body to resume a conversation. If the ID does not exist a new session is created with that ID. Set `SOVRANT_SESSION_JSONL=true` to also write to legacy JSONL files.

For the full persistence architecture, see [persistence.md](persistence.md).

---

## AskUserQuestion Tool

The `AskUserQuestion` tool cannot pause an SSE stream to wait for a response. When the model calls it the server returns a fixed message:

```
[User input is not available in server mode. Please proceed without it.]
```

---

## Eval Endpoints

### List Eval Suites — `GET /v1/evals`

Returns all available eval suites found in `.sovrant/evals/` and `~/.sovrant/evals/`.

### Eval History — `GET /v1/evals/{suiteName}/history`

Returns trend data (pass rates, durations) for a named suite from `~/.sovrant/evals/results/`.

### Run Eval Suite — `POST /v1/evals/run`

```json
{ "suite_name": "my-suite", "tag": "regression" }
```

Runs the named suite (optionally filtered by tag) and returns the full report with per-eval results.

---

## Swarm Endpoints

### Start Swarm — `POST /v1/swarm`

Starts a swarm orchestration. Returns an SSE stream of swarm events (plan creation, task start/complete/fail, quality gate, final result).

```json
{
  "prompt": "Refactor auth to use JWT",
  "team": "backend-team",
  "dry_run": false
}
```

- `prompt` (required) — the task to decompose and execute
- `team` (optional) — orchestrated team whose members should be used as swarm workers
- `dry_run` (optional) — if `true`, only decompose and return the plan without executing

### Swarm Status — `GET /v1/swarm/{id}`

Returns the current status and task states for a swarm.

### Swarm Events — `GET /v1/swarm/{id}/events`

Replays the full event log for a swarm session from the `swarm_events` table (Phase 37.5 — previously read from JSONL files).

### Swarm Defaults — `GET /v1/swarm/config` and `PUT /v1/swarm/config`

The settings a swarm starts with, such as `enabled`, `max_concurrent`, `max_token_budget`, `quality_gate`, `task_timeout_seconds` and `permissions` (`ask`, `accept-edits` or `yolo`). Anyone signed in can read them and only an admin can save them. A save replaces them all, so send the ones you want to keep. They apply to `POST /v1/swarm` after the Server restarts.

### List Swarm Sessions — `GET /v1/swarm/sessions`

Returns recorded swarm session IDs, most-recently-active first. As of Phase 37.5 the response is sourced from the `swarm_events` table and supports server-side filtering:

| Query parameter | Meaning |
|---|---|
| `workspace_id` | Restrict to swarms whose events were stamped with this workspace |
| `project_id`   | Restrict to swarms whose events were stamped with this project |
| `limit`        | Maximum number of swarm IDs to return |

When `POST /v1/swarm` runs, the workspace/project scope is taken from `WorkspaceContextMiddleware` (`HttpContext.Items["WorkspaceId"]`) and the optional `X-Project-Id` request header — every event written during that swarm's run is stamped with that scope, so subsequent calls to `GET /v1/swarm/sessions?workspace_id=…` will only see swarms the caller was scoped to.

Legacy JSONL session files from before Phase 37.5 can be imported into the table with the CLI helper:

```
sovrant db import-swarm [--dir <path>] [--delete-source]
```

## User Management

CRUD over the `users` table plus per-user data views. **Auth model:** these endpoints require an **admin** bearer token — an `svt_*` token belonging to a user with `users.role = 'admin'`. Non-admin callers receive `403 Forbidden`. Self-service profile and token routes that don't require admin live under `/v1/users/me/*` (see [Self-Service](#self-service) below).

`DELETE /v1/users/{id}` flips `status='inactive'`; the row is preserved so all FK references (workspaces, projects, sessions, audit) remain valid. An admin can delete someone for good with `?permanent=true` (not their own account).

**Mass-assignment protection.** Request bodies only accept client-writable fields (`username`, `email`, `role`, `team`, `status`). `user_id`, `created_at`, and `updated_at` are server-controlled and cannot be set via JSON.

**Validation.**
- `username` must match `^[a-zA-Z0-9._-]{1,64}$`
- `email` is optional, ≤ 254 chars, must contain `@` and `.`
- `role` ∈ {`user`, `admin`}
- `status` ∈ {`active`, `inactive`}
- `team` is optional, ≤ 64 chars

### Create User — `POST /v1/users`

Request:
```json
{
  "username": "alice",
  "email": "alice@example.com",
  "role": "user",
  "team": "engineering"
}
```

Response (`201 Created`):
```json
{
  "user_id": "usr_a1b2c3d4e5f60718",
  "username": "alice",
  "email": "alice@example.com",
  "role": "user",
  "team": "engineering",
  "status": "active",
  "created_at": "2026-04-06T...",
  "updated_at": "2026-04-06T..."
}
```

The server generates a `usr_{16hex}` `user_id` and **auto-creates a personal workspace** for the new user (mirrors the seeded default user behavior). Returns `400` for validation failures and `409` if the username or email is already taken.

### List Users — `GET /v1/users`

Query params: `status`, `role`, `team`, `limit` (1–1000, default 100), `offset` (default 0).

Response:
```json
{ "users": [ ... ], "count": 5, "total": 17 }
```

### Get User — `GET /v1/users/{id}`

Returns the user profile with derived stats: `session_count`, `total_input_tokens`, `total_output_tokens`, `total_cost_usd`, and `last_seen_at` (computed from `MAX(updated_at)` on the user's sessions; `null` if the user has no sessions).

### Update User — `PUT /v1/users/{id}`

Request body — every field optional; only the provided fields are changed:
```json
{ "username": "alice2", "email": "new@example.com", "role": "admin", "team": "ops", "status": "active" }
```

Returns `404` if the user does not exist, `400` for validation failures, `409` for unique-constraint violations.

### Deactivate User — `DELETE /v1/users/{id}`

Sets `status='inactive'`. Returns `409` if the target is the **server boot identity** (the row matching `SOVRANT_USER_ID` / OS username) — deactivating it would brick session seeding on the next restart.

### Reactivate User — `POST /v1/users/{id}/reactivate`

Restores `status='active'` for a previously deactivated user.

### List User Sessions — `GET /v1/users/{id}/sessions`

Query params: `limit`, `offset`. Returns session IDs newest-first.

### Get User Usage — `GET /v1/users/{id}/usage`

Query params: `model`, `from`, `to`. Returns aggregated token totals plus a per-model breakdown sourced from `token_usage`.

### List User Audit — `GET /v1/users/{id}/audit`

Query param: `limit`. Joins `audit_governance` through `sessions.user_id`. Sessions are stamped with the authenticated caller's `user_id` at creation (pulled from the `svt_*` token), so audit views reflect real per-user activity.

---

## Self-Service

Routes scoped to the authenticated caller. Every endpoint resolves the target user from the `svt_*` token's identity — there is no `{userId}` path parameter to forge.

### Profile — `GET /v1/users/me`

Returns the caller's own profile plus derived stats (same shape as `GET /v1/users/{id}`).

### Issue Token — `POST /v1/users/me/tokens`

Issues a new `svt_*` bearer token for the caller. The plaintext secret is returned **exactly once** — capture it immediately.

Request:
```json
{
  "name": "laptop-dev",
  "scopes": "chat,sessions",
  "expires_at": "2026-12-31T23:59:59Z"
}
```

All fields optional. `scopes` is a free-form comma-separated string persisted for future use (not yet enforced beyond admin/user roles). `expires_at` is optional — omit for a non-expiring token.

Response (`201 Created`):
```json
{
  "token": {
    "token_id": "tok_...",
    "user_id": "usr_...",
    "name": "laptop-dev",
    "scopes": "chat,sessions",
    "created_at": "2026-04-09T...",
    "last_used_at": null,
    "expires_at": "2026-12-31T23:59:59+00:00",
    "revoked_at": null
  },
  "plaintext": "svt_BASE64URL..."
}
```

### List Tokens — `GET /v1/users/me/tokens`

Returns the caller's tokens (metadata only — no plaintext, no hash).

### Revoke Token — `DELETE /v1/users/me/tokens/{tokenId}`

Marks the token as revoked (`revoked_at = now()`). Callers cannot revoke tokens they do not own — the server verifies ownership by listing the caller's tokens before issuing the revoke, returning `404` otherwise.

---

## Workspace Endpoints

Workspaces are the top-level organizational unit. Every user gets a personal workspace on creation. Team workspaces are created via the API.

### List Workspaces — `GET /v1/workspaces`

Returns workspaces the authenticated user belongs to.

### Create Workspace — `POST /v1/workspaces`

```json
{ "name": "Engineering", "slug": "engineering" }
```

Returns `201` with the created workspace. The caller is automatically added as owner.

### Get Workspace — `GET /v1/workspaces/{id}`

### Update Workspace — `PUT /v1/workspaces/{id}`

```json
{ "name": "New Name", "slug": "new-slug" }
```

### Delete Workspace — `DELETE /v1/workspaces/{id}`

Personal workspaces cannot be deleted (returns `400`).

### List Members — `GET /v1/workspaces/{id}/members`

### Add Member — `POST /v1/workspaces/{id}/members`

```json
{ "user_id": "usr_...", "role": "editor" }
```

### Remove Member — `DELETE /v1/workspaces/{id}/members/{userId}`

### Create Invite — `POST /v1/workspaces/{id}/invites`

```json
{ "email": "bob@example.com", "role": "editor" }
```

Returns the invite with a one-time token.

### Delete Invite — `DELETE /v1/workspaces/{id}/invites/{inviteId}`

### Accept Invite — `POST /v1/workspaces/invites/accept`

```json
{ "token": "invite-token-here" }
```

### Get Config — `GET /v1/workspaces/{id}/config`

### Update Config — `PUT /v1/workspaces/{id}/config`

```json
{ "key": "value" }
```

### Get Usage — `GET /v1/workspaces/{id}/usage`

Returns aggregated token usage for the workspace.

### List Memory — `GET /v1/workspaces/{id}/memory`

Query param: `layer` (optional filter by memory layer). A private entry is returned only to its owner.

### Save Memory — `POST /v1/workspaces/{id}/memory`

```json
{ "layer": "project", "content": "Remember this", "confidence": 0.9, "is_private": false }
```

### Delete Memory — `DELETE /v1/workspaces/{id}/memory/{memoryId}`

---

## Your Own Memory

What the Memory page shows. Every call acts as the signed-in person.

### List — `GET /v1/users/me/memory`

Query params: `kind` (`notes`, the default, `patterns`, `instincts` or `summaries`), `q`, `offset`, `limit`. Returns `{ "items": [...], "total": 12 }`.

### Add a Note — `POST /v1/users/me/memory`

```json
{ "content": "I like short answers." }
```

The note is private and is used in your chats.

### Delete — `DELETE /v1/users/me/memory/{id}`

Query param: `kind` (`notes`, the default, `patterns` or `instincts`). Patterns and instincts that belong to nobody can only be removed by an admin.

The SDK has `listMyMemory`, `addMyNote` and `deleteMyMemory`.

---

## Project Endpoints

Projects belong to a workspace and provide scoping for sessions, artifacts, memory, and config.

**Team and Private (Phase 149).** A project is **Team** (every member of the workspace can open it) or **Private** (its members, plus workspace admins). The person who creates a project is its **Lead** (there is no owner column); only a Lead can switch a project between Team and Private, and a workspace admin appoints a Lead for a project that has none. A project's visibility never changes a conversation's own Private flag. `visibility` is returned as `"Team"` or `"Private"` and accepted in either case. Refusals carry a `code`:

| Status | `code` | When |
|---|---|---|
| 400 | `invalid_visibility` | Not `team` or `private` |
| 403 | `not_lead` | Only the project's Lead (or, for members, delete and appointing a Lead, a workspace admin) can do that |
| 403 | `no_access` | You can't open that project |
| 409 | `no_lead` | The project has no Lead yet; a workspace admin appoints one first |
| 409 | `confirmation_required` | See *Move a conversation to a project* |

### List Projects — `GET /v1/workspaces/{wid}/projects`

Query param: `includeArchived` (optional, default false). Private projects are listed only to their members and workspace admins.

### Create Project — `POST /v1/workspaces/{wid}/projects`

```json
{ "name": "API", "slug": "api", "description": "Backend API", "visibility": "team" }
```

`visibility` is optional (`team` by default). The caller is added as the project's Lead.

### Get Project — `GET /v1/projects/{id}`

### Update Project — `PUT /v1/projects/{id}`

```json
{ "name": "New Name", "slug": "new-slug", "description": "Updated" }
```

### Delete Project — `DELETE /v1/projects/{id}`

The project's Lead or a workspace admin. The project's conversations **move to "No project"** (they are never deleted); its folders, members, config, project memory, artifacts and generated documents are **deleted**. Returns `{ "deleted": "proj-…", "artifacts_deleted": 3, "documents_deleted": 2 }`. Call *Delete impact* first to show what that will be.

### Delete impact — `GET /v1/projects/{id}/delete-impact`

Phase 149. Counts what a delete would remove or move, without changing anything. Same permission as delete.

```json
{ "impact": { "conversations": 7, "conversations_of_others": 2, "folders": 3, "members": 3, "memory_entries": 4 }, "artifacts": 3, "documents": 2 }
```

`artifacts` counts every file in the project's artifact store; `documents` is the part of those that are generated documents (`.docx`, `.xlsx`, `.pptx`, `.pdf`), since a generated document is an artifact.

### Set visibility — `PUT /v1/projects/{id}/visibility`

Phase 149. Lead only.

```json
{ "visibility": "private", "keep_user_ids": ["sam@example.com"] }
```

Going Private leaves exactly `keep_user_ids` plus the Leads as members (only workspace members can be kept; nobody is added unasked), so members not listed lose access. Going Team leaves the member list as it is. Returns the project.

### Preview a visibility change — `POST /v1/projects/{id}/visibility/preview`

Same body, changes nothing. Returns `{ "loses_access": ["priya@example.com"], "workspace_members": 12 }`: the workspace members who would lose access (workspace admins always keep it and aren't listed). Lead only.

### Appoint a Lead — `POST /v1/projects/{id}/lead`

```json
{ "user_id": "alex.morgan@example.com" }
```

A workspace admin, or an existing Lead. The person must be in the project's workspace (`400` otherwise); they're added as a member first if needed.

### Archive Project — `POST /v1/projects/{id}/archive`

### Unarchive Project — `POST /v1/projects/{id}/unarchive`

### List Members — `GET /v1/projects/{id}/members`

### Add Member — `POST /v1/projects/{id}/members`

```json
{ "user_id": "sam@example.com", "role": "contributor" }
```

A workspace admin or the project's Lead. Roles: `lead`, `contributor`, `viewer`.

### Remove Member — `DELETE /v1/projects/{id}/members/{userId}`

A workspace admin or the project's Lead.

### Get Config — `GET /v1/projects/{id}/config`

Query param: `resolved` (optional, merge with workspace config).

### Update Config — `PUT /v1/projects/{id}/config`

Two keys hold the project's folders on disk (Phase 161). Only the project's Lead can change them, and a system folder or one outside the admin limit is refused with 400.

| Key | Value |
|---|---|
| `folders.on_disk` | JSON array of full paths on the server, as a string: `"[\"/srv/site\"]"`. An empty array means "ask first"; no value means no limit. |
| `folders.save_here` | The listed folder that new files go to. |

### List Sessions — `GET /v1/projects/{id}/sessions`

### Get Usage — `GET /v1/projects/{id}/usage`

### Get Memory — `GET /v1/projects/{id}/memory`

Query param: `layer` (optional filter by memory layer). A private entry is returned only to its owner.

### Add Memory — `POST /v1/projects/{id}/memory`

```json
{ "content": "Use British spelling.", "layer": "note", "is_private": false }
```

Needs write access to the project.

### Delete Memory — `DELETE /v1/projects/{id}/memory/{memoryId}`

The SDK has `getProjectMemory`, `addProjectMemory` and `deleteProjectMemory`.

---

## Team Endpoints

Teams are named groups of agents that can be run together. Each team member has a role, system prompt, and optional agent template.

### Create Team — `POST /v1/teams`

```json
{ "name": "reviewers", "workspaceId": "ws_...", "projectId": "proj_..." }
```

### List Teams — `GET /v1/teams`

Query param: `workspaceId` (optional filter).

### Get Team — `GET /v1/teams/{id}`

Returns the team record and its members.

### Delete Team — `DELETE /v1/teams/{id}`

### Update Team Run Profile — `PUT /v1/teams/{id}/profile` *(Phase 78 Path 2)*

Partial update for the per-team run profile. Any field omitted (or set to `null`) keeps its current value. Enum fields are case-insensitive strings; invalid values return 400. Field names use `snake_case` to match the rest of the route file.

```json
{
  "run_mode": "parallel",
  "max_concurrent": 4,
  "file_locks_enabled": true,
  "quality_gate_enabled": true,
  "quality_gate_threshold": 8,
  "decomposition_mode": "roleAware"
}
```

| Field | Type | Allowed values |
|---|---|---|
| `run_mode` | string | `sequential`, `parallel`, `swarm` |
| `max_concurrent` | int | ≥ 1 |
| `file_locks_enabled` | bool | — |
| `quality_gate_enabled` | bool | — |
| `quality_gate_threshold` | int | 0–10 |
| `decomposition_mode` | string | `off`, `roleAware`, `open` |

Returns `{ "team": { ...full updated team... } }`. Returns 404 if the team does not exist. Used by the inline run-profile editor on the Orchestration page in both embedded and remote modes.

### Add Member — `POST /v1/teams/{id}/members`

```json
{ "name": "alice", "role": "reviewer", "template": "code-reviewer", "systemPrompt": "..." }
```

A member added from an agent definition takes its prompt and tools when you give none.

### Remove Member — `DELETE /v1/teams/{id}/members/{memberId}`

### List Members — `GET /v1/teams/{id}/members`

### Run Team — `POST /v1/teams/{id}/runs`

```json
{
  "goal": "Review auth module for security issues",
  "decompose": true,
  "lockFiles": true,
  "qualityGate": true,
  "maxParallel": 4,
  "projectId": "proj_..."
}
```

Returns the run result with `run_id`, `status`, `output`, and `tokens_used`. The request waits for the run to end. Anything that needs approval during it is refused.

---

## Run Endpoints

Agent runs are recorded for teams, swarms, and workflows.

### Get Run — `GET /v1/runs/{id}`

### List Runs — `GET /v1/runs`

Query params: `workspaceId`, `projectId`, `memberId` (the agent that ran), `userId`, `teamId`, `kind`, `status`, `limit`.

---

## Agents

SDK: `listAgents`, `getAgent`, `createAgent`, `updateAgent`, `deleteAgent`, `runAgent`.

### List, read and change — `/v1/agents`

`GET /v1/agents` returns `{ "agents": [...] }` and `GET /v1/agents/{name}` one definition. Admins add with `POST /v1/agents`, change with `PUT /v1/agents/{name}` and remove with `DELETE /v1/agents/{name}`:

```json
{ "name": "release-notes", "system_prompt": "You write release notes.", "description": "", "role": "General", "recommended_level": "Standard", "allowed_tools": [] }
```

A name is up to 80 lower-case letters, digits and hyphens. An empty `allowed_tools` means every tool. Deleting a built-in agent you changed puts the original back; a built-in you haven't changed can't be deleted.

### Run one — `POST /v1/agents/{name}/runs`

```json
{ "prompt": "Summarise this week", "project_id": null, "folder_id": null, "ask": true }
```

The answer is a stream, like a chat. The first event is `run_started` with the `run_id` and the last is `run_finished`, with the output and, if it failed, `error`. The run uses your model and the Server's Governance. With `"ask": true` the stream also sends what needs approval; answer it on `POST /v1/sessions/{run_id}/asks/{askId}`. Without it, those actions are refused.

---

## Webhook Endpoint

`POST /v1/webhook` is the entry point for inbound events from third-party systems (Slack, Teams, Discord, custom). The endpoint normalizes payloads into a Sovrant turn and returns the agent's response. See [`docs/webhooks.md`](webhooks.md) for the full integration guide, signature verification, and provider-specific payload shapes.

```json
{
  "source": "slack",
  "user_id": "U123",
  "thread_id": "T456",
  "message": "list open PRs",
  "callback_url": "https://hooks.slack.com/...",
  "model": "claude-sonnet-4-6"
}
```

Response: `{ "text": "...", "tool_calls": [...], "errors": [] }`.

---

## Workflow Endpoints

Workflows (formerly "missions") are goal-driven, multi-step agent tasks tracked through their lifecycle. The `/v1/missions*` paths were replaced by `/v1/workflows*` in Phase 129 with no alias. `Sovrant.Server` also runs `WorkflowSchedulerService`, which advances `Planning`/`Running` workflows in the background (`SOVRANT_WORKFLOW_POLL_SECONDS`, default 20; `SOVRANT_WORKFLOW_MAX_CONCURRENT`, default 3).

### Create Workflow — `POST /v1/workflows`

```json
{ "goal": "Migrate to v2 API", "session_id": "optional", "workspace_id": "ws_...", "project_id": "proj_..." }
```

A `project_id` puts the workflow in that project's workspace. Anyone but an admin has to be able to open the project, or be a member of the `workspace_id`; the same goes for `POST /v1/workflows/plan`.

If `session_id` is omitted, the workflow gets its own linked chat session (id = workflow id), seeded with the goal.

### List Workflows — `GET /v1/workflows`

Query params: `ownerUserId`, `status`, `limit`.

### Get Workflow — `GET /v1/workflows/{id}`

### Run Workflow — `POST /v1/workflows/{id}/run`

Drives the workflow forward one engine cycle. `409` if the workflow was created for review and has no plan yet. With `?wait=false` it answers `202` once the run is under way and the run carries on; watch the journal or the progress.

### Step progress — `GET /v1/workflows/{id}/progress`

`{ "steps": { "0": { "state": "done", "took": "00:00:12" } } }`, keyed by the step's index in the plan. Empty before the first run. Owner or admin. SDK: `getWorkflowProgress`, `startWorkflow`.

### Get Events — `GET /v1/workflows/{id}/events`

Returns the full event journal.

### Export Workflow — `GET /v1/workflows/{id}/export`

Query param: `format` (`markdown` default, or `json`).

### Plan a Workflow — `POST /v1/workflows/plan` (2.0)

Creates a workflow and has the model plan it **without running it**. Body: `goal` (required), and optional `session_id`, `workspace_id`, `project_id`. Returns `201` with the workflow in `awaitingHuman` and its plan in `plan_json`. Review or edit it with `PUT …/plan`, then `POST …/run` runs that exact plan. The scheduler never runs a workflow created here; only `POST …/run` does. If planning fails, the response is `422` (not 5xx, so clients don't retry and create duplicates) and the workflow is kept as `failed`, with the reason in its `failed` event. If the caller disconnects, it is `cancelled`.

### Edit a Plan — `PUT /v1/workflows/{id}/plan` (2.0)

Replaces the plan with edited steps before the workflow runs. Body: `{ "steps": [ { "intent": "…", "expected_outcome": "…", "tier": "high|standard|fast" } ] }`; `expected_outcome` and `tier` are optional. Steps without an intent are dropped; `400` if none remain. `409` once the workflow has run (its plan is history by then). Owner or admin.

### Cancel a Workflow — `POST /v1/workflows/{id}/cancel` (2.0)

Journals a `cancelled` event and moves the workflow to `cancelled`. `409` if it already completed, failed or was cancelled. Owner or admin.

### Workflow Privacy — `PATCH /v1/workflows/{id}/privacy`

Body: `{ "isPrivate": true|false }`. Owner only. (Sessions and agent runs have the same route: `PATCH /v1/sessions/{id}/privacy`, `PATCH /v1/agent-runs/{id}/privacy`.)

---

## MCP Servers

### List MCP Servers — `GET /v1/mcp/servers`

Names and connection status only; configuration (commands, headers, env) is never returned. Each entry:

| Field | Meaning |
|---|---|
| `name` | Server name |
| `connected` | Whether a client is connected right now |
| `state` | `connected`, `connecting` or `unavailable` (2.0) |
| `message` | When unavailable: one friendly sentence, e.g. "Couldn't reach api.example.com. Check your internet connection. Retrying automatically." (2.0) |
| `kind` | When unavailable: `dns`, `unreachable`, `credentials`, `tls` or `other` (2.0) |
| `retrying` / `next_retry_at` | Whether an automatic retry is scheduled (after 10 s, 1 min, 5 min; never for `credentials`) (2.0) |

### Retry an MCP Server — `POST /v1/mcp/servers/{name}/retry` (2.0)

Admin only. Connects now (cancelling any scheduled retry) and returns the server's new status in the same shape. `404` for an unknown server.

---

## Engine Endpoints

Internal engine inspection and recovery.

### Get Trace — `GET /v1/engine/runs/{id}/trace`

Returns the full trace for a runtime run.

### List In-Flight — `GET /v1/engine/runs/in-flight`

Returns runtime run IDs that crashed mid-step.

### Recover — `POST /v1/engine/runs/recover`

Attempts to recover crashed runs. Returns `{ "recovered": ["run_id_1", ...] }`.

### Delete Run — `DELETE /v1/engine/runs/{id}`

Deletes all trace rows for a runtime run. Returns `{ "runtime_run_id": "...", "deleted_rows": N }`.

---

## Artifact Endpoints

Artifacts are files produced by agent runs, scoped by workspace and project.

### List Artifacts — `GET /v1/artifacts`

Query params: `workspace_id`, `project_id`, `run_id`.

### Download Artifact — `GET /v1/artifacts/{path}`

Returns the artifact file content with appropriate content type.

### Delete Artifacts — `DELETE /v1/artifacts/{runId}`

Query params: `workspace_id`, `project_id`. Deletes all artifacts for a run.

---

## Registry Endpoints

Read-only registries for tools, skills, and agent templates.

### List Tools — `GET /v1/tools`

Returns `{ "tools": [...], "count": N }`.

### Get Tool — `GET /v1/tools/{name}`

Returns the tool definition including parameters schema.

### List Skills — `GET /v1/skills`

Returns `{ "skills": [...], "count": N }`.

### Get Skill — `GET /v1/skills/{name}`

Returns the skill definition including body (markdown content).

### Library — `/v1/library`

What people give agents to read. Every call takes `workspace_id` (your own workspace when left out) and acts as you.

| Call | Does |
|---|---|
| `GET /v1/library` | Lists what you can see |
| `GET /v1/library/viewer` | Your role, and the projects you can see (`true` where you can add) |
| `GET /v1/library/{id}/text` | The text agents read |
| `POST /v1/library/pages` | Writes a page: `name`, `text`, `scope` (`me`, `project`, `team`), `project_id`, `use` (`relevant`, `always`, `off`) |
| `POST /v1/library/documents?file_name=` | Adds a document, the file as the body (up to 25 MB) |
| `PUT /v1/library/{id}/content?file_name=` | Replaces a document's file |
| `PATCH /v1/library/{id}` | Changes `name`, `text`, `scope` or `use` |
| `DELETE /v1/library/{id}` | Removes it |

### Team Skills — `/v1/team-skills`

The skills a team adds. The same `workspace_id` rule applies.

| Call | Does |
|---|---|
| `GET /v1/team-skills`, `GET /v1/team-skills/{id}` | Lists them; reads one with its files |
| `GET /v1/team-skills/{id}/export` | The files as a zip |
| `POST /v1/team-skills` | Adds one: `skill_md`, or `name`, `description`, `command`, `instructions`; with `scope` and `project_id` |
| `POST /v1/team-skills/zip` | Adds a skill folder sent as a zip (up to 5 MB) |
| `POST /v1/team-skills/git/find`, `.../git/import` | Looks at a repository, then imports chosen `paths` at that `commit` |
| `POST /v1/team-skills/{id}/copy` | Makes your own copy |
| `PATCH /v1/team-skills/{id}` | Changes `skill_md`, `scope` or `use` (`added`, `fits`) |
| `PUT /v1/team-skills/{id}/scripts` | `allowed`: whether its scripts can run (admin only) |
| `GET`, `POST /v1/team-skills/{id}/update` | Reads, then applies, an update from Git |
| `DELETE /v1/team-skills/{id}` | Removes it |
| `PUT /v1/team-skills-settings` | `git_admins_only` |

### A Chat's Skills — `GET`, `PUT /v1/sessions/{id}/skills`

`GET` returns `skills` (what the chat carries) and `available` (the team skills it could). `PUT` takes `skills`: team skill ids or `builtin:name`.

### List Agent Templates — `GET /v1/agents/templates`

Returns `{ "templates": [...], "count": N }`.

### Get Agent Template — `GET /v1/agents/templates/{name}`

Returns the template including system prompt.

---

## Command Center — `GET /v1/command-center/state` (Phase 89/90)

Aggregates everything currently in flight for the Command Center cockpit (Web `/command`, Desktop `CommandCenterView`). Read-only — no write controls in the MVP scope.

**Query parameters**

| Parameter | Required | Description |
|---|---|---|
| `owner_user_id` | No | Filter to a single owner. Defaults to the authenticated user. Admin tokens may pass any user. |

**Response**

```json
{
  "active_workflows": 1,
  "active_team_runs": 0,
  "active_agent_runs": 2,
  "active_sessions": 3,
  "rows": [
    {
      "kind": "agent-run",
      "title": "research-agent",
      "status": "running",
      "preview": "gathering sources...",
      "last_activity": "2026-05-02T18:24:11Z",
      "cost_usd": 0.0124,
      "detail_route": "/activity?run=run-abc"
    }
  ],
  "generated_at": "2026-05-02T18:24:13Z"
}
```

The cockpit polls this endpoint every 30 seconds. `rows` are sorted by `last_activity` descending, paginated. Each row points at an existing detail surface via `detail_route` so the Command Center never duplicates UIs. Private records appear with `"title": null` and `"preview": null` (masked) — their existence is acknowledged for accountability but content is hidden from non-owners.

---

## User Dashboard — `GET /v1/user-dashboard/state` (Phase 98)

Aggregates the signed-in user's cross-workspace activity. Differs from Command Center: shows completed and historical records (not just in-flight), scoped to what the requesting user owns or can see. Read-only.

**Visibility rules (enforced server-side):**

| Record type | Visible to requesting user |
|---|---|
| Own records (any privacy) | Always visible |
| Teammates' public records (same workspace) | Visible |
| Teammates' private records | Never returned — excluded entirely |

**Response**

```json
{
  "active_workflows": 1,
  "active_team_runs": 0,
  "active_agent_runs": 2,
  "active_sessions": 3,
  "rows": [
    {
      "kind": "session",
      "title": "my session",
      "status": "idle",
      "preview": "last message preview...",
      "last_activity": "2026-05-26T10:00:00Z",
      "is_private": false,
      "owner_username": "alice",
      "detail_route": "/activity?session=sess-abc"
    }
  ],
  "generated_at": "2026-05-26T10:00:01Z"
}
```

`rows` include `is_private` so the frontend can render a privacy indicator. The dashboard polls every 30 seconds and preserves the current page across refreshes. Reached via the 👤 rail nav icon on both Web (`/dashboard`) and Desktop.

---

## Cost Tracking — `GET /v1/cost` (Phase 55)

Returns cost tracking data from the OpenRouter pricing model. Query param: `range` (`daily`, `weekly`, `monthly`, `all`; default `daily`).

```json
{
  "range": "daily",
  "total_cost_usd": 1.42,
  "sessions": [ ... ],
  "by_model": [ ... ]
}
```

If cost tracking is disabled (`SOVRANT_COST_PROVIDER=none`), returns `{ "enabled": false, "message": "..." }`.

---

## SignalR Hub — `/hubs/chat` (Phase 61)

`Sovrant.Server` exposes a SignalR hub at `/hubs/chat` for real-time streaming to the web frontend. This is the transport layer for `SOVRANT_RUNTIME_MODE=remote`.

### Authentication

Standard WebSocket upgrades cannot send `Authorization` headers. The `BearerTokenMiddleware` accepts `?access_token=<token>` on `/hubs/*` paths as an alternative to the header.

### Hub Methods

| Method | Direction | Description |
|---|---|---|
| `StreamTurn(sessionId, userMessage)` | Client → Server | Streams an agentic turn as `IAsyncEnumerable<RuntimeEventDto>` |
| `StreamTurnWithApprovals(sessionId, userMessage, permissionMode?)` | Client → Server | The same, for a client that can ask a person. Questions arrive in the stream as `approval_requested`. `permissionMode` changes the conversation's mode; leave it null to keep it |
| `StreamTurnWithFiles(sessionId, userMessage, permissionMode, files)` | Client → Server | `StreamTurnWithApprovals` for a message with attached files; `files` is their ids |
| `AnswerApproval(questionId, answer)` | Client → Server | Answers a question from this connection |
| `ConfirmTool(questionId)` / `DenyTool(questionId)` | Client → Server | Short forms: allow once, or decline |
| `CancelTurn` | Client → Server | Cancels the current turn |

### RuntimeEventDto

All 13 `RuntimeEvent` subtypes are mapped to a flat JSON-friendly `RuntimeEventDto` with a string `Type` discriminator. The DTO lives in `Sovrant.Runtime.Conversation` so both `Sovrant.Server` (serialization) and `Sovrant.Web` (deserialization) can reference it without a cross-project dependency.

### Tool Confirmation Flow

When a tool needs a person's approval, or a folder on disk that isn't allowed yet, a turn started with `StreamTurnWithApprovals` sends an event with `type` `approval_requested` and an `approval`: `question_id`, the tool and its input, and the choices for a command, the folder question, or a plan (`steps`). The turn waits until the same connection calls `AnswerApproval`. A command is answered with a decision (`AllowOnce`, `AllowForChat`, `AllowForHour`, `AlwaysAllow`, `Deny`), a folder with a choice (`AllowForChat`, `AllowAndKeep`, `Decline`) and, for *where to save*, the folder. A plan is answered with `plan`: `approved` and the `steps` to do, which the person may have changed. The server remembers what was allowed and for how long. The agent's own questions are not sent on this connection: they show in the chat and the person replies with their next message. The [chat API](#chat-completions--post-v1chatcompletions) with `ask`, and `/v1/ag-ui` (interrupt `sovrant:question`, resumed with `{"answer": "…"}`), do send them.

The question goes only to the turn that raised it. It counts as declined when the turn is stopped, when the client disconnects, and for turns nobody can answer: `StreamTurn`, the REST API, schedules and webhooks. A conversation that belongs to someone else is reported as not found.

### Dual-Mode Web Frontend

`Sovrant.Web` supports two runtime modes controlled by `SOVRANT_RUNTIME_MODE`:

- **`embedded`** (default) — The agentic loop runs in-process via `AddSovrantRuntime()`. The web app is self-contained with its own SQLite database.
- **`remote`** — The web app connects to an external `Sovrant.Server` via SignalR + REST using `AddSovrantClient()`. All Blazor components depend on interfaces (`IRuntimeSessionPool`, `ISessionStore`, `IToolRegistry`, `IArtifactStore`, `IToolConfirmationHandler`), so the same pages work in both. Pages that still read the app's own database (Home, Knowledge, Agents and the Admin pages other than Users) say **Not available while connected**; Chat, Projects, Settings, Users and Help work. `Sovrant.Desktop` connects the same way (Settings > Connection, or `SOVRANT_SERVER_URL`). Bringing the rest over is Phase 146.

### Web in front of a Server

Set `SOVRANT_RUNTIME_MODE=remote` and `SOVRANT_SERVER_URL` on Web. Each browser signs in with its own email and password, which the server checks. Web keeps that person's server token encrypted in its own store and ends it when the sign-in ends (signing out, an admin's revoke, or a timeout). A person disabled on the server is signed out of Web.

- Set `SOVRANT_TRUSTED_PROXIES` on the server to Web's address. Without it, everyone's sign-in attempts count against Web's one address and share the server's rate limit (`SOVRANT_AUTH_RATE_LIMIT_RPM`, default 20 a minute).
- Set `SOVRANT_BIND` on the server if Web runs on another machine, and use `https://` between them ([ssl.md](ssl.md)).
- Run one Web. Several Web or Server instances are Phase 146 step 5.
