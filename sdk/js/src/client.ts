import { parseSSEStream } from "./sse.js";
import type {
  GenerateWorkflowPlanRequest,
  WorkflowPlanStep,
  AddProjectMemberRequest,
  AddTeamMemberRequest,
  AddTeamMemberResponse,
  AddWorkspaceMemberRequest,
  AgentDefinition,
  AgentDefinitionInput,
  AgentRunResult,
  RunAgentOptions,
  AgentRun,
  AgentRunFilter,
  AgentTemplateDetail,
  AgentTemplateSummary,
  ApprovalStatus,
  Ask,
  AskAnswer,
  AuthIdentity,
  AuthTokenResponse,
  ChangePasswordRequest,
  CommandCenterState,
  IssueResetTokenResponse,
  KnowledgeSaveResponse,
  LoginRequest,
  McpServerEntry,
  ArtifactEntry,
  ArtifactScope,
  ApiToken,
  RegisterRequest,
  RegisterResponse,
  RegistrationStatus,
  SessionFile,
  SessionFileList,
  ProjectFileListing,
  CodeFolderGrantRequest,
  CodeFolderSettings,
  CodeFolderUse,
  GovernanceSettings,
  GovernanceChanges,
  CommandTestResult,
  FolderPathResult,
  Provider,
  ProviderModels,
  MyModel,
  MyPreferences,
  PreferenceChanges,
  NewProvider,
  ProviderChange,
  SignInOptions,
  UseResetTokenRequest,
  ChatCallOptions,
  ChatCompletionChunk,
  ChatCompletionRequest,
  ChatCompletionResponse,
  ChatMessage,
  CostDisabled,
  CostSummary,
  CreateInviteRequest,
  CreateWorkflowRequest,
  CreateProjectRequest,
  CreateTeamRequest,
  CreateUserRequest,
  CreateWorkspaceRequest,
  EvalReportSummary,
  EvalRunRequest,
  EvalRunResponse,
  EvalSuite,
  IssueTokenRequest,
  IssueTokenResponse,
  Workflow,
  WorkflowEvent,
  WorkflowStepProgress,
  ModelsResponse,
  Project,
  ProjectMember,
  ProjectUsage,
  RuntimeTraceEntry,
  SaveMemoryRequest,
  MyMemoryKind,
  MyMemoryQuery,
  AddProjectMemoryRequest,
  ServerConfig,
  SessionConfig,
  SessionConfigUpdate,
  SessionDetail,
  SessionListResponse,
  SessionFolder,
  CreateSessionFolderRequest,
  UpdateSessionFolderRequest,
  MoveSessionToProjectRequest,
  MoveImpact,
  SetProjectVisibilityRequest,
  ProjectVisibilityPreview,
  ProjectDeleteImpact,
  SkillDetail,
  SkillSummary,
  SovrantClientOptions,
  StatusResponse,
  StreamCallbacks,
  SwarmEvent,
  SwarmConfig,
  LibraryItem,
  LibraryViewer,
  LibraryPageInput,
  LibraryPlaceInput,
  TeamSkill,
  TeamSkillDetail,
  TeamSkillInput,
  GitSkillFind,
  TeamSkillUpdate,
  SwarmResult,
  SwarmRunRequest,
  SwarmSseEvent,
  SwarmStreamCallbacks,
  Team,
  TeamMember,
  TeamRunRequest,
  TeamRunResponse,
  ToolDefinition,
  UpdateProjectRequest,
  UpdateTeamProfileRequest,
  UpdateUserRequest,
  UpdateWorkspaceRequest,
  UsageInfo,
  UsageSummary,
  UserAuditEvent,
  UserListFilter,
  UserProfile,
  UserUsage,
  WebhookRequest,
  WebhookResponse,
  Workspace,
  WorkspaceInvite,
  WorkspaceMember,
  WorkspaceMemoryEntry,
  WorkspaceUsage,
} from "./types.js";

const DEFAULT_MAX_RETRIES = 3;
const DEFAULT_TIMEOUT_MS = 120_000;
const BASE_RETRY_DELAYS = [1000, 2000, 4000];
const ALLOWED_PROTOCOLS = ["http:", "https:"];
const ALLOWED_EXPORT_FORMATS = ["markdown", "json"];

function workspaceQuery(workspaceId?: string): string {
  return workspaceId ? `?workspace_id=${encodeURIComponent(workspaceId)}` : "";
}

function allowedProvidersUrl(workspaceId?: string): string {
  return workspaceId ? `/v1/workspaces/${encodeURIComponent(workspaceId)}/providers` : "/v1/providers/default-set";
}

function projectFilesUrl(projectId: string, route: string, folder?: string, path?: string): string {
  const query = new URLSearchParams();
  if (folder) query.set("folder", folder);
  if (path) query.set("path", path);
  const text = query.toString();
  return `/v1/projects/${encodeURIComponent(projectId)}/files${route}${text ? `?${text}` : ""}`;
}

function withQuery(path: string, query: Record<string, string | undefined>): string {
  const pairs = Object.entries(query).filter((p): p is [string, string] => p[1] !== undefined);
  return pairs.length === 0 ? path : `${path}?${new URLSearchParams(pairs)}`;
}

function inWorkspace(path: string, workspaceId?: string): string {
  return withQuery(path, { workspace_id: workspaceId });
}

/** A file sent as the request body. */
function fileUpload(method: string, content: Blob | ArrayBuffer | Uint8Array): RequestInit {
  return { method, body: content as BodyInit, headers: { "Content-Type": "application/octet-stream" } };
}

/**
 * Typed client for the Sovrant server API.
 *
 * Handles authentication, SSE streaming, session management, retry on
 * transient errors, and tool event dispatch.
 *
 * @example
 * ```ts
 * const client = new SovrantClient({
 *   baseUrl: "http://localhost:5200",
 *   token: "your-secret-token",
 *   model: "gpt-4o-mini",
 * });
 *
 * // Non-streaming
 * const response = await client.chat("Hello!");
 * console.log(response.text);
 *
 * // Streaming
 * await client.stream("Explain async/await", {
 *   onText: (chunk) => process.stdout.write(chunk),
 *   onComplete: ({ usage }) => console.log(usage),
 * });
 * ```
 */
export class SovrantClient {
  private readonly baseUrl: string;
  private readonly token: string;
  private readonly model?: string;
  private readonly sessionId?: string;
  private readonly maxRetries: number;
  private readonly timeoutMs: number;
  private readonly llmApiKey?: string;
  private readonly llmBaseUrl?: string;

  constructor(options: SovrantClientOptions) {
    const trimmed = options.baseUrl.replace(/\/+$/, "");
    // Validate URL protocol to prevent javascript:, file:, data: etc.
    try {
      const parsed = new URL(trimmed);
      if (!ALLOWED_PROTOCOLS.includes(parsed.protocol)) {
        throw new Error(
          `Invalid baseUrl protocol "${parsed.protocol}". Only http: and https: are allowed.`
        );
      }
    } catch (err) {
      if (err instanceof TypeError) {
        throw new Error(`Invalid baseUrl: "${trimmed}" is not a valid URL.`);
      }
      throw err;
    }

    if (!options.token || typeof options.token !== "string") {
      throw new Error("A non-empty token string is required.");
    }

    this.baseUrl = trimmed;
    this.token = options.token;
    this.model = options.model;
    this.sessionId = options.sessionId;
    this.maxRetries = options.maxRetries ?? DEFAULT_MAX_RETRIES;
    this.timeoutMs = options.timeoutMs ?? DEFAULT_TIMEOUT_MS;
    this.llmApiKey = options.llmApiKey;
    this.llmBaseUrl = options.llmBaseUrl;
  }

  /** Prevent credential leakage via JSON.stringify / console.log. */
  toJSON(): Record<string, unknown> {
    return {
      baseUrl: this.baseUrl,
      model: this.model,
      sessionId: this.sessionId,
      maxRetries: this.maxRetries,
      timeoutMs: this.timeoutMs,
      token: "[REDACTED]",
      llmApiKey: this.llmApiKey !== undefined ? "[REDACTED]" : undefined,
      llmBaseUrl: this.llmBaseUrl,
    };
  }

  // ── Chat ──────────────────────────────────────────────────────────────

  /**
   * Send a message and get a complete (non-streaming) response.
   * Returns the assistant text and token usage.
   */
  async chat(
    message: string,
    options?: ChatCallOptions
  ): Promise<{ text: string; usage?: UsageInfo }> {
    const req = this.buildRequest(message, false, options);
    const res = await this.fetchWithRetry("/v1/chat/completions", {
      method: "POST",
      body: JSON.stringify(req),
      headers: this.buildLlmHeaders(options),
    });
    const data = (await res.json()) as ChatCompletionResponse;
    return {
      text: data.choices?.[0]?.message?.content ?? "",
      usage: data.usage,
    };
  }

  /**
   * Send a message and stream the response via SSE.
   * Invokes callbacks for text chunks, tool events, and completion.
   */
  async stream(
    message: string,
    callbacks: StreamCallbacks,
    options?: ChatCallOptions
  ): Promise<void> {
    const req = this.buildRequest(message, true, options);
    const res = await this.fetchWithRetry("/v1/chat/completions", {
      method: "POST",
      body: JSON.stringify(req),
      headers: this.buildLlmHeaders(options),
    });

    let fullText = "";
    let usage: UsageInfo | undefined;

    try {
      for await (const chunk of parseSSEStream(res)) {
        // Text content
        const content = chunk.choices?.[0]?.delta?.content;
        if (content) {
          fullText += content;
          try { callbacks.onText?.(content); } catch { /* callback error — non-fatal */ }
        }

        // Tool events (Sovrant extension)
        if (chunk.sovrant) {
          try {
            if (chunk.sovrant.event === "tool_use") {
              callbacks.onToolUse?.(chunk.sovrant);
            } else if (chunk.sovrant.event === "tool_result") {
              callbacks.onToolResult?.(chunk.sovrant);
            } else if (chunk.sovrant.event === "ask" && chunk.sovrant.ask) {
              // Not awaited: the stream carries on while the person decides.
              Promise.resolve(callbacks.onAsk?.(chunk.sovrant.ask)).catch(() => { /* callback error — non-fatal */ });
            }
          } catch { /* callback error — non-fatal */ }
        }

        // Usage info (final chunk)
        if (chunk.usage) {
          usage = chunk.usage;
        }
      }

      callbacks.onComplete?.({ text: fullText, usage });
    } catch (err) {
      callbacks.onError?.(
        err instanceof Error ? err : new Error(String(err))
      );
    }
  }

  /**
   * Returns an async iterable of raw SSE chunks for advanced use cases.
   */
  async *streamRaw(
    message: string,
    options?: ChatCallOptions
  ): AsyncGenerator<ChatCompletionChunk> {
    const req = this.buildRequest(message, true, options);
    const res = await this.fetchWithRetry("/v1/chat/completions", {
      method: "POST",
      body: JSON.stringify(req),
      headers: this.buildLlmHeaders(options),
    });
    yield* parseSSEStream(res);
  }

  /** Answer what a streamed turn asked (POST /v1/sessions/{id}/asks/{askId}). */
  async answerAsk(sessionId: string, askId: string, answer: AskAnswer): Promise<void> {
    await this.fetchWithRetry(
      `/v1/sessions/${encodeURIComponent(sessionId)}/asks/${encodeURIComponent(askId)}`,
      { method: "POST", body: JSON.stringify(answer) }
    );
  }

  // ── Files attached to a chat ──────────────────────────────────────────

  /**
   * Add a file to a chat (POST /v1/sessions/{id}/files). Send it with a message
   * by naming its id in `files`. Up to 10 files a message, 25 MB each.
   */
  async addSessionFile(sessionId: string, name: string, content: Blob): Promise<SessionFile> {
    const form = new FormData();
    form.append("file", content, name);
    const res = await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}/files`, {
      method: "POST",
      body: form,
    });
    return (await res.json()) as SessionFile;
  }

  /** A chat's files, oldest first (GET /v1/sessions/{id}/files). */
  async listSessionFiles(sessionId: string): Promise<SessionFileList> {
    const res = await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}/files`);
    return (await res.json()) as SessionFileList;
  }

  /** Download a chat's file. Read the content with `res.blob()` or `res.arrayBuffer()`. */
  async downloadSessionFile(sessionId: string, fileId: string): Promise<Response> {
    return this.fetchWithRetry(
      `/v1/sessions/${encodeURIComponent(sessionId)}/files/${encodeURIComponent(fileId)}`
    );
  }

  /** Remove a file that has not been sent. A sent file stays with its chat. */
  async removeSessionFile(sessionId: string, fileId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/sessions/${encodeURIComponent(sessionId)}/files/${encodeURIComponent(fileId)}`,
      { method: "DELETE" }
    );
  }

  // ── Project code folders ──────────────────────────────────────────────

  /**
   * What is at a path of a project's code folder (GET /v1/projects/{id}/files).
   * Without `folder`, the first code folder. Read only.
   */
  async listProjectFiles(projectId: string, folder?: string, path?: string): Promise<ProjectFileListing> {
    const res = await this.fetchWithRetry(projectFilesUrl(projectId, "", folder, path));
    return (await res.json()) as ProjectFileListing;
  }

  /** Download one file of a code folder. Read the content with `res.blob()` or `res.arrayBuffer()`. */
  async downloadProjectFile(projectId: string, folder: string, path: string): Promise<Response> {
    return this.fetchWithRetry(projectFilesUrl(projectId, "/content", folder, path));
  }

  /** Download a folder of a code folder as a .zip. */
  async downloadProjectFolder(projectId: string, folder: string, path?: string): Promise<Response> {
    return this.fetchWithRetry(projectFilesUrl(projectId, "/zip", folder, path));
  }

  // ── Code folders (admin) ──────────────────────────────────────────────

  /** Everything on the Governance page, apart from code folders (admin). */
  async getGovernance(): Promise<GovernanceSettings> {
    const res = await this.fetchWithRetry("/v1/governance");
    return (await res.json()) as GovernanceSettings;
  }

  /** Change the named settings; the rest stay as they are (admin). */
  async updateGovernance(changes: GovernanceChanges): Promise<GovernanceSettings> {
    const res = await this.fetchWithRetry("/v1/governance", {
      method: "PATCH",
      body: JSON.stringify(changes),
    });
    return (await res.json()) as GovernanceSettings;
  }

  /** What the command rules would do with a command. Nothing is run (admin). */
  async testCommand(command: string): Promise<CommandTestResult> {
    const res = await this.fetchWithRetry("/v1/governance/test-command", {
      method: "POST",
      body: JSON.stringify({ command }),
    });
    return (await res.json()) as CommandTestResult;
  }

  /** What the folder rules say about a path on the server (admin). */
  async testPath(path: string): Promise<FolderPathResult> {
    const res = await this.fetchWithRetry("/v1/governance/test-path", {
      method: "POST",
      body: JSON.stringify({ path }),
    });
    return (await res.json()) as FolderPathResult;
  }

  /** The server's code folders, who works in them, and every project (GET /v1/governance/code-folders). */
  async getCodeFolders(): Promise<CodeFolderSettings> {
    const res = await this.fetchWithRetry("/v1/governance/code-folders");
    return (await res.json()) as CodeFolderSettings;
  }

  /** Replace the code folders and who works in them. */
  async setCodeFolders(folders: string[], use: CodeFolderUse): Promise<CodeFolderSettings> {
    const res = await this.fetchWithRetry("/v1/governance/code-folders", {
      method: "PUT",
      body: JSON.stringify({ folders, use }),
    });
    return (await res.json()) as CodeFolderSettings;
  }

  /** The code folders given to one person, for their chats outside a project. */
  async getPersonCodeFolders(userId: string): Promise<CodeFolderGrantRequest> {
    const res = await this.fetchWithRetry(`/v1/users/${encodeURIComponent(userId)}/disk-folders`);
    return (await res.json()) as CodeFolderGrantRequest;
  }

  /** Give a person these folders (inside the code folders). An empty list takes them away. */
  async setPersonCodeFolders(userId: string, grant: CodeFolderGrantRequest): Promise<void> {
    await this.fetchWithRetry(`/v1/users/${encodeURIComponent(userId)}/disk-folders`, {
      method: "PUT",
      body: JSON.stringify(grant),
    });
  }

  /** Give a project these folders (inside the code folders). An empty list takes them away. */
  async setProjectCodeFolders(projectId: string, grant: CodeFolderGrantRequest): Promise<void> {
    await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/disk-folders`, {
      method: "PUT",
      body: JSON.stringify(grant),
    });
  }

  // ── Providers (admin) ─────────────────────────────────────────────────

  /** Every provider on the server (GET /v1/providers). A key is never returned. */
  async listProviders(): Promise<Provider[]> {
    const res = await this.fetchWithRetry("/v1/providers");
    return ((await res.json()) as { providers: Provider[] }).providers;
  }

  async getProvider(id: string): Promise<Provider> {
    const res = await this.fetchWithRetry(`/v1/providers/${encodeURIComponent(id)}`);
    return (await res.json()) as Provider;
  }

  async addProvider(provider: NewProvider): Promise<Provider> {
    const res = await this.fetchWithRetry("/v1/providers", { method: "POST", body: JSON.stringify(provider) });
    return (await res.json()) as Provider;
  }

  /** Leave `api_key` out to keep the stored key. */
  async updateProvider(id: string, change: ProviderChange): Promise<Provider> {
    const res = await this.fetchWithRetry(`/v1/providers/${encodeURIComponent(id)}`, {
      method: "PUT",
      body: JSON.stringify(change),
    });
    return (await res.json()) as Provider;
  }

  async deleteProvider(id: string): Promise<void> {
    await this.fetchWithRetry(`/v1/providers/${encodeURIComponent(id)}`, { method: "DELETE" });
  }

  /** Ask the provider, from the server, whether it answers. */
  async testProvider(id: string, options?: { base_url?: string; api_key?: string }): Promise<{ ok: boolean; message: string }> {
    const res = await this.fetchWithRetry(`/v1/providers/${encodeURIComponent(id)}/test`, {
      method: "POST",
      body: JSON.stringify(options ?? {}),
    });
    return (await res.json()) as { ok: boolean; message: string };
  }

  async listProviderModels(id: string): Promise<string[]> {
    const res = await this.fetchWithRetry(`/v1/providers/${encodeURIComponent(id)}/models`);
    return ((await res.json()) as { models: string[] }).models;
  }

  /** The providers a team workspace may use. Without an id, those of every personal workspace. */
  async getAllowedProviders(workspaceId?: string): Promise<string[]> {
    const res = await this.fetchWithRetry(allowedProvidersUrl(workspaceId));
    return ((await res.json()) as { provider_ids: string[] }).provider_ids;
  }

  async setAllowedProviders(providerIds: string[], workspaceId?: string): Promise<void> {
    await this.fetchWithRetry(allowedProvidersUrl(workspaceId), {
      method: "PUT",
      body: JSON.stringify({ provider_ids: providerIds }),
    });
  }

  /** Every workspace on the server (admin). */
  async listAllWorkspaces(): Promise<Workspace[]> {
    const res = await this.fetchWithRetry("/v1/workspaces?all=true");
    return ((await res.json()) as { workspaces: Workspace[] }).workspaces;
  }

  // ── Your model and settings ───────────────────────────────────────────

  /** The providers and models you may use. Without a workspace id, your personal one. */
  async listMyModels(workspaceId?: string): Promise<ProviderModels[]> {
    const res = await this.fetchWithRetry(`/v1/users/me/models${workspaceQuery(workspaceId)}`);
    return ((await res.json()) as { providers: ProviderModels[] }).providers;
  }

  /** Your pick. Both fields are null when you have none, or the workspace doesn't allow it. */
  async getMyModel(workspaceId?: string): Promise<MyModel> {
    const res = await this.fetchWithRetry(`/v1/users/me/model${workspaceQuery(workspaceId)}`);
    return (await res.json()) as MyModel;
  }

  /** Pick the model your chats run on. Nothing is picked for you. */
  async setMyModel(providerId: string, model: string, workspaceId?: string): Promise<void> {
    await this.fetchWithRetry(`/v1/users/me/model${workspaceQuery(workspaceId)}`, {
      method: "PUT",
      body: JSON.stringify({ provider_id: providerId, model }),
    });
  }

  async getMyPreferences(): Promise<MyPreferences> {
    const res = await this.fetchWithRetry("/v1/users/me/preferences");
    return (await res.json()) as MyPreferences;
  }

  /** Change the named preferences. A null value goes back to the default. */
  async updateMyPreferences(changes: PreferenceChanges): Promise<MyPreferences> {
    const res = await this.fetchWithRetry("/v1/users/me/preferences", {
      method: "PATCH",
      body: JSON.stringify(changes),
    });
    return (await res.json()) as MyPreferences;
  }

  // ── Webhook ───────────────────────────────────────────────────────────

  /** Send a message via the webhook endpoint. */
  async webhook(request: WebhookRequest): Promise<WebhookResponse> {
    const res = await this.fetchWithRetry("/v1/webhook", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as WebhookResponse;
  }

  // ── Config ────────────────────────────────────────────────────────────

  /** Get the current server configuration. */
  async getConfig(): Promise<ServerConfig> {
    const res = await this.fetchWithRetry("/v1/config");
    return (await res.json()) as ServerConfig;
  }

  /** Update the server configuration. */
  async updateConfig(
    updates: Partial<ServerConfig>
  ): Promise<ServerConfig> {
    const res = await this.fetchWithRetry("/v1/config", {
      method: "PUT",
      body: JSON.stringify(updates),
    });
    return (await res.json()) as ServerConfig;
  }

  // ── Status ────────────────────────────────────────────────────────────

  /** Get server status including provider health, session pool, and routing info. */
  async getStatus(): Promise<StatusResponse> {
    const res = await this.fetchWithRetry("/v1/status");
    return (await res.json()) as StatusResponse;
  }

  /** Get available models. */
  async getModels(): Promise<ModelsResponse> {
    const res = await this.fetchWithRetry("/v1/models");
    return (await res.json()) as ModelsResponse;
  }

  // ── Sessions ──────────────────────────────────────────────────────────

  /** List all session IDs. */
  async listSessions(): Promise<SessionListResponse> {
    const res = await this.fetchWithRetry("/v1/sessions");
    return (await res.json()) as SessionListResponse;
  }

  /** Get session details including message history and token totals. */
  async getSession(sessionId: string): Promise<SessionDetail> {
    const res = await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}`);
    return (await res.json()) as SessionDetail;
  }

  /** Delete a session. */
  async deleteSession(sessionId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/sessions/${encodeURIComponent(sessionId)}`,
      { method: "DELETE" }
    );
  }

  // ── Conversation folders (Phase 133) ─────────────────────────────────

  /** List the caller's whole folder tree (folders are private to their owner). */
  async listSessionFolders(): Promise<{ folders: SessionFolder[] }> {
    const res = await this.fetchWithRetry("/v1/session-folders");
    return (await res.json()) as { folders: SessionFolder[] };
  }

  /** Create a folder; pass `parent_folder_id` to nest it (max 5 levels). */
  async createSessionFolder(request: CreateSessionFolderRequest): Promise<SessionFolder> {
    const res = await this.fetchWithRetry("/v1/session-folders", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as SessionFolder;
  }

  /** Rename and/or move a folder. `parent_folder_id: null` moves it to the top level. */
  async updateSessionFolder(folderId: string, request: UpdateSessionFolderRequest): Promise<SessionFolder> {
    const res = await this.fetchWithRetry(`/v1/session-folders/${encodeURIComponent(folderId)}`, {
      method: "PATCH",
      body: JSON.stringify(request),
    });
    return (await res.json()) as SessionFolder;
  }

  /** Delete a folder. Its conversations and subfolders move up to its parent — nothing else is deleted. */
  async deleteSessionFolder(folderId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/session-folders/${encodeURIComponent(folderId)}`, { method: "DELETE" });
  }

  /** File a conversation into a folder, or pass `null` to unfile it. */
  async moveSessionToFolder(sessionId: string, folderId: string | null): Promise<void> {
    await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}/folder`, {
      method: "PUT",
      body: JSON.stringify({ folder_id: folderId }),
    });
  }

  /**
   * Phase 149 — move one of your conversations into a project (and optionally one of your folders in it).
   * A move that lets more people read the conversation rejects with a 409 (`code: "confirmation_required"`, with `impact`)
   * unless `confirm_widening` is true; `make_private` sets it Private in the same call. Never changes its Private flag otherwise.
   */
  async moveSessionToProject(sessionId: string, request: MoveSessionToProjectRequest): Promise<void> {
    await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}/project`, {
      method: "PUT",
      body: JSON.stringify(request),
    });
  }

  /** Phase 149 — what moving the conversation into `projectId` (omit for "No project") would change. Changes nothing. */
  async getSessionMoveImpact(sessionId: string, projectId?: string | null): Promise<MoveImpact> {
    const qs = projectId ? `?project_id=${encodeURIComponent(projectId)}` : "";
    const res = await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}/move-impact${qs}`);
    return (await res.json()) as MoveImpact;
  }

  /** Get session-level config overrides (model, permission mode). */
  async getSessionConfig(sessionId: string): Promise<SessionConfig> {
    const res = await this.fetchWithRetry(
      `/v1/sessions/${encodeURIComponent(sessionId)}/config`
    );
    return (await res.json()) as SessionConfig;
  }

  /** Update session-level config overrides. */
  async updateSessionConfig(
    sessionId: string,
    update: SessionConfigUpdate
  ): Promise<void> {
    await this.fetchWithRetry(
      `/v1/sessions/${encodeURIComponent(sessionId)}/config`,
      { method: "PUT", body: JSON.stringify(update) }
    );
  }

  /** Export a session as markdown or JSON. */
  async exportSession(
    sessionId: string,
    format: "markdown" | "json" = "markdown"
  ): Promise<string> {
    if (!ALLOWED_EXPORT_FORMATS.includes(format)) {
      throw new Error(
        `Invalid export format "${format}". Allowed: ${ALLOWED_EXPORT_FORMATS.join(", ")}`
      );
    }
    const res = await this.fetchWithRetry(
      `/v1/sessions/${encodeURIComponent(sessionId)}/export?format=${encodeURIComponent(format)}`
    );
    return res.text();
  }

  // ── Usage ─────────────────────────────────────────────────────────────

  /** Get per-session token usage summary. */
  async getUsage(): Promise<UsageSummary> {
    const res = await this.fetchWithRetry("/v1/usage");
    return (await res.json()) as UsageSummary;
  }

  // ── Cost ──────────────────────────────────────────────────────────────

  /**
   * Get the cost dashboard summary from GET /v1/cost.
   *
   * Returns a {@link CostSummary} with token totals, estimated USD spend,
   * per-session and per-model breakdowns. If the cost dashboard is disabled
   * server-side, returns a {@link CostDisabled} object instead — discriminate
   * via the `enabled` field.
   */
  async getCost(options?: {
    range?: "daily" | "weekly" | "monthly" | "all";
  }): Promise<CostSummary | CostDisabled> {
    const params = new URLSearchParams();
    if (options?.range) params.set("range", options.range);
    const qs = params.toString();
    const res = await this.fetchWithRetry(`/v1/cost${qs ? `?${qs}` : ""}`);
    return (await res.json()) as CostSummary | CostDisabled;
  }

  // ── Health ────────────────────────────────────────────────────────────

  /** Check server health (unauthenticated). */
  async health(): Promise<{ status: string }> {
    const controller = new AbortController();
    const timeoutId = setTimeout(() => controller.abort(), this.timeoutMs);
    try {
      const res = await fetch(`${this.baseUrl}/health`, {
        signal: controller.signal,
      });
      if (!res.ok) {
        const body = await res.text().catch(() => "");
        throw new SovrantApiError(res.status, body, `${this.baseUrl}/health`);
      }
      return (await res.json()) as { status: string };
    } catch (err) {
      if (err instanceof DOMException && err.name === "AbortError") {
        throw new SovrantTimeoutError(`${this.baseUrl}/health`, this.timeoutMs);
      }
      throw err;
    } finally {
      clearTimeout(timeoutId);
    }
  }

  // ── Auth (Phase 85 — Identity & Login Parity) ─────────────────────────

  /**
   * Register a new user with email + password (POST /v1/auth/register).
   * Unauthenticated.
   *
   * Returns either an `AuthTokenResponse` (auto-approve path — call
   * `setToken()` to start authenticating subsequent requests) or a
   * pending-approval acknowledgement when the admin approval gate is on.
   * Use `isPendingApproval()` to discriminate.
   */
  async register(request: RegisterRequest): Promise<RegisterResponse> {
    const res = await this.fetchWithRetry("/v1/auth/register", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as RegisterResponse;
  }

  /**
   * Log in with email + password (POST /v1/auth/login). Unauthenticated.
   * Returns an `svt_*` token the caller should use for subsequent requests.
   */
  async login(request: LoginRequest): Promise<AuthTokenResponse> {
    const res = await this.fetchWithRetry("/v1/auth/login", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as AuthTokenResponse;
  }

  /**
   * Log out (POST /v1/auth/logout). Revokes the current bearer token on
   * the server. The local SDK token is unchanged — call `setToken("")` if
   * you want the client to stop sending it.
   */
  async logout(): Promise<void> {
    await this.fetchWithRetry("/v1/auth/logout", { method: "POST" });
  }

  /**
   * Cheap identity probe (GET /v1/auth/me). Returns `{ user_id, role }` only.
   * For the full profile + derived stats use `getMe()`.
   */
  async getAuthIdentity(): Promise<AuthIdentity> {
    const res = await this.fetchWithRetry("/v1/auth/me");
    return (await res.json()) as AuthIdentity;
  }

  /** Change the caller's own password (POST /v1/auth/change-password). */
  async changePassword(request: ChangePasswordRequest): Promise<void> {
    await this.fetchWithRetry("/v1/auth/change-password", {
      method: "POST",
      body: JSON.stringify(request),
    });
  }

  /**
   * Consume an admin-issued reset token to set a new password
   * (POST /v1/auth/use-reset-token). Unauthenticated.
   */
  async useResetToken(request: UseResetTokenRequest): Promise<void> {
    await this.fetchWithRetry("/v1/auth/use-reset-token", {
      method: "POST",
      body: JSON.stringify(request),
    });
  }

  /** Is open registration enabled? (GET /v1/auth/registration/status). */
  async getRegistrationStatus(): Promise<RegistrationStatus> {
    const res = await this.fetchWithRetry("/v1/auth/registration/status");
    return (await res.json()) as RegistrationStatus;
  }

  /** What a sign-in page needs before anyone is signed in (GET /v1/auth/sign-in-options). */
  async getSignInOptions(): Promise<SignInOptions> {
    const res = await this.fetchWithRetry("/v1/auth/sign-in-options");
    return (await res.json()) as SignInOptions;
  }

  /** Admin: open registration (POST /v1/auth/registration/open). */
  async openRegistration(): Promise<RegistrationStatus> {
    const res = await this.fetchWithRetry("/v1/auth/registration/open", {
      method: "POST",
    });
    return (await res.json()) as RegistrationStatus;
  }

  /** Admin: close registration (POST /v1/auth/registration/close). */
  async closeRegistration(): Promise<RegistrationStatus> {
    const res = await this.fetchWithRetry("/v1/auth/registration/close", {
      method: "POST",
    });
    return (await res.json()) as RegistrationStatus;
  }

  /** Admin: read approval-gate status (GET /v1/auth/approval/status). */
  async getApprovalStatus(): Promise<ApprovalStatus> {
    const res = await this.fetchWithRetry("/v1/auth/approval/status");
    return (await res.json()) as ApprovalStatus;
  }

  /** Admin: require admin approval for new registrations. */
  async enableApproval(): Promise<ApprovalStatus> {
    const res = await this.fetchWithRetry("/v1/auth/approval/enable", {
      method: "POST",
    });
    return (await res.json()) as ApprovalStatus;
  }

  /** Admin: stop requiring admin approval for new registrations. */
  async disableApproval(): Promise<ApprovalStatus> {
    const res = await this.fetchWithRetry("/v1/auth/approval/disable", {
      method: "POST",
    });
    return (await res.json()) as ApprovalStatus;
  }

  // ── Users (Me) ────────────────────────────────────────────────────────

  /** Get the authenticated user's profile. */
  async getMe(): Promise<UserProfile> {
    const res = await this.fetchWithRetry("/v1/users/me");
    return (await res.json()) as UserProfile;
  }

  /** Issue a new API token for the authenticated user. */
  async issueToken(request?: IssueTokenRequest): Promise<IssueTokenResponse> {
    const res = await this.fetchWithRetry("/v1/users/me/tokens", {
      method: "POST",
      body: JSON.stringify(request ?? {}),
    });
    return (await res.json()) as IssueTokenResponse;
  }

  /** List all API tokens for the authenticated user. */
  async listTokens(): Promise<{ tokens: ApiToken[]; count: number }> {
    const res = await this.fetchWithRetry("/v1/users/me/tokens");
    return (await res.json()) as { tokens: ApiToken[]; count: number };
  }

  /** Revoke an API token by ID. */
  async revokeToken(tokenId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/users/me/tokens/${encodeURIComponent(tokenId)}`,
      { method: "DELETE" }
    );
  }

  // ── Users (Admin) ─────────────────────────────────────────────────────

  /** Create a new user (admin only). */
  async createUser(request: CreateUserRequest): Promise<UserProfile> {
    const res = await this.fetchWithRetry("/v1/users", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as UserProfile;
  }

  /** List users with optional filters (admin only). */
  async listUsers(filter?: UserListFilter): Promise<{ users: UserProfile[]; count: number; total: number }> {
    const params = new URLSearchParams();
    if (filter?.status) params.set("status", filter.status);
    if (filter?.role) params.set("role", filter.role);
    if (filter?.team) params.set("team", filter.team);
    if (filter?.limit !== undefined) params.set("limit", String(filter.limit));
    if (filter?.offset !== undefined) params.set("offset", String(filter.offset));
    const qs = params.toString();
    const res = await this.fetchWithRetry(`/v1/users${qs ? `?${qs}` : ""}`);
    return (await res.json()) as { users: UserProfile[]; count: number; total: number };
  }

  /** Get a user by ID (admin or self). */
  async getUser(userId: string): Promise<UserProfile> {
    const res = await this.fetchWithRetry(`/v1/users/${encodeURIComponent(userId)}`);
    return (await res.json()) as UserProfile;
  }

  /** Update a user (admin only). */
  async updateUser(userId: string, request: UpdateUserRequest): Promise<UserProfile> {
    const res = await this.fetchWithRetry(`/v1/users/${encodeURIComponent(userId)}`, {
      method: "PUT",
      body: JSON.stringify(request),
    });
    return (await res.json()) as UserProfile;
  }

  /** Deactivate a user (admin only). Soft-delete — sets status to inactive. */
  async deactivateUser(userId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/users/${encodeURIComponent(userId)}`, {
      method: "DELETE",
    });
  }

  /** Delete a user for good (admin only). Not your own account. */
  async deleteUser(userId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/users/${encodeURIComponent(userId)}?permanent=true`, {
      method: "DELETE",
    });
  }

  /** Reactivate a deactivated user (admin only). */
  async reactivateUser(userId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/users/${encodeURIComponent(userId)}/reactivate`, {
      method: "POST",
    });
  }

  /**
   * Issue a one-time password reset token for a user (admin only).
   * The plaintext token has a 24-hour TTL and is returned exactly once.
   * The user redeems it via `useResetToken()`.
   */
  async issueResetToken(userId: string): Promise<IssueResetTokenResponse> {
    const res = await this.fetchWithRetry(
      `/v1/users/${encodeURIComponent(userId)}/reset-password`,
      { method: "POST" }
    );
    return (await res.json()) as IssueResetTokenResponse;
  }

  /**
   * Approve a pending registration (admin only). Returns 409 if the user is
   * not in pending state.
   */
  async approveUser(userId: string): Promise<{ approved: string }> {
    const res = await this.fetchWithRetry(
      `/v1/users/${encodeURIComponent(userId)}/approve`,
      { method: "POST" }
    );
    return (await res.json()) as { approved: string };
  }

  /** List session IDs owned by a user (admin or self). */
  async listUserSessions(
    userId: string,
    options?: { limit?: number; offset?: number }
  ): Promise<{ sessions: string[]; count: number }> {
    const params = new URLSearchParams();
    if (options?.limit !== undefined) params.set("limit", String(options.limit));
    if (options?.offset !== undefined) params.set("offset", String(options.offset));
    const qs = params.toString();
    const res = await this.fetchWithRetry(
      `/v1/users/${encodeURIComponent(userId)}/sessions${qs ? `?${qs}` : ""}`
    );
    return (await res.json()) as { sessions: string[]; count: number };
  }

  /** Get usage stats for a user (admin or self). */
  async getUserUsage(
    userId: string,
    options?: { model?: string; from?: string; to?: string }
  ): Promise<UserUsage> {
    const params = new URLSearchParams();
    if (options?.model) params.set("model", options.model);
    if (options?.from) params.set("from", options.from);
    if (options?.to) params.set("to", options.to);
    const qs = params.toString();
    const res = await this.fetchWithRetry(
      `/v1/users/${encodeURIComponent(userId)}/usage${qs ? `?${qs}` : ""}`
    );
    return (await res.json()) as UserUsage;
  }

  /** Get audit log for a user (admin or self). */
  async getUserAudit(
    userId: string,
    options?: { limit?: number }
  ): Promise<{ events: UserAuditEvent[]; count: number }> {
    const params = new URLSearchParams();
    if (options?.limit !== undefined) params.set("limit", String(options.limit));
    const qs = params.toString();
    const res = await this.fetchWithRetry(
      `/v1/users/${encodeURIComponent(userId)}/audit${qs ? `?${qs}` : ""}`
    );
    return (await res.json()) as { events: UserAuditEvent[]; count: number };
  }

  // ── Workspaces ────────────────────────────────────────────────────────

  /** List workspaces the authenticated user belongs to. */
  async listWorkspaces(): Promise<{ workspaces: Workspace[] }> {
    const res = await this.fetchWithRetry("/v1/workspaces");
    return (await res.json()) as { workspaces: Workspace[] };
  }

  /** Create a new team workspace. */
  async createWorkspace(request: CreateWorkspaceRequest): Promise<Workspace> {
    const res = await this.fetchWithRetry("/v1/workspaces", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as Workspace;
  }

  /** Get a workspace by ID. */
  async getWorkspace(workspaceId: string): Promise<Workspace> {
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}`);
    return (await res.json()) as Workspace;
  }

  /** Update a workspace. */
  async updateWorkspace(workspaceId: string, request: UpdateWorkspaceRequest): Promise<Workspace> {
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}`, {
      method: "PUT",
      body: JSON.stringify(request),
    });
    return (await res.json()) as Workspace;
  }

  /** Delete a workspace. Personal workspaces cannot be deleted. */
  async deleteWorkspace(workspaceId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}`, {
      method: "DELETE",
    });
  }

  /** List members of a workspace. */
  async listWorkspaceMembers(workspaceId: string): Promise<{ members: WorkspaceMember[] }> {
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/members`);
    return (await res.json()) as { members: WorkspaceMember[] };
  }

  /** Add a member to a workspace. */
  async addWorkspaceMember(workspaceId: string, request: AddWorkspaceMemberRequest): Promise<void> {
    await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/members`, {
      method: "POST",
      body: JSON.stringify(request),
    });
  }

  /** Remove a member from a workspace. */
  async removeWorkspaceMember(workspaceId: string, userId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/workspaces/${encodeURIComponent(workspaceId)}/members/${encodeURIComponent(userId)}`,
      { method: "DELETE" }
    );
  }

  /** Create a workspace invite. */
  async createWorkspaceInvite(workspaceId: string, request: CreateInviteRequest): Promise<WorkspaceInvite> {
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/invites`, {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as WorkspaceInvite;
  }

  /** Delete a workspace invite. */
  async deleteWorkspaceInvite(workspaceId: string, inviteId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/workspaces/${encodeURIComponent(workspaceId)}/invites/${encodeURIComponent(inviteId)}`,
      { method: "DELETE" }
    );
  }

  /** Accept a workspace invite by token. */
  async acceptWorkspaceInvite(token: string): Promise<void> {
    await this.fetchWithRetry("/v1/workspaces/invites/accept", {
      method: "POST",
      body: JSON.stringify({ token }),
    });
  }

  /** Get workspace configuration. */
  async getWorkspaceConfig(workspaceId: string): Promise<{ config: Record<string, string> }> {
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/config`);
    return (await res.json()) as { config: Record<string, string> };
  }

  /** Update workspace configuration. */
  async updateWorkspaceConfig(workspaceId: string, values: Record<string, string>): Promise<void> {
    await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/config`, {
      method: "PUT",
      body: JSON.stringify(values),
    });
  }

  /** Get workspace usage stats. */
  async getWorkspaceUsage(workspaceId: string): Promise<WorkspaceUsage> {
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/usage`);
    return (await res.json()) as WorkspaceUsage;
  }

  /** List workspace memory entries. */
  async listWorkspaceMemory(
    workspaceId: string,
    layer?: string
  ): Promise<{ memory: WorkspaceMemoryEntry[] }> {
    const qs = layer ? `?layer=${encodeURIComponent(layer)}` : "";
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/memory${qs}`);
    return (await res.json()) as { memory: WorkspaceMemoryEntry[] };
  }

  /** Save a workspace memory entry. */
  async saveWorkspaceMemory(workspaceId: string, request: SaveMemoryRequest): Promise<WorkspaceMemoryEntry> {
    const res = await this.fetchWithRetry(`/v1/workspaces/${encodeURIComponent(workspaceId)}/memory`, {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as WorkspaceMemoryEntry;
  }

  /** Delete a workspace memory entry. */
  async deleteWorkspaceMemory(workspaceId: string, memoryId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/workspaces/${encodeURIComponent(workspaceId)}/memory/${encodeURIComponent(memoryId)}`,
      { method: "DELETE" }
    );
  }

  // ── Your own memory ───────────────────────────────────────────────────

  /**
   * Your notes, or the patterns, instincts or session summaries learned from your chats.
   * Notes are {@link WorkspaceMemoryEntry}; the other kinds are returned as Server stores them.
   */
  async listMyMemory<T = WorkspaceMemoryEntry>(query: MyMemoryQuery = {}): Promise<{ items: T[]; total: number }> {
    const params = new URLSearchParams();
    for (const [key, value] of Object.entries(query)) {
      if (value !== undefined) params.set(key, String(value));
    }
    const qs = params.size ? `?${params.toString()}` : "";
    const res = await this.fetchWithRetry(`/v1/users/me/memory${qs}`);
    return (await res.json()) as { items: T[]; total: number };
  }

  /** Add a private note that is used in your chats. */
  async addMyNote(content: string): Promise<WorkspaceMemoryEntry> {
    const res = await this.fetchWithRetry("/v1/users/me/memory", {
      method: "POST",
      body: JSON.stringify({ content }),
    });
    return (await res.json()) as WorkspaceMemoryEntry;
  }

  /** Delete one of your notes, patterns or instincts. */
  async deleteMyMemory(id: string, kind: Exclude<MyMemoryKind, "summaries"> = "notes"): Promise<void> {
    await this.fetchWithRetry(`/v1/users/me/memory/${encodeURIComponent(id)}?kind=${kind}`, { method: "DELETE" });
  }

  // ── Projects ──────────────────────────────────────────────────────────

  /** List projects in a workspace. */
  async listProjects(
    workspaceId: string,
    options?: { includeArchived?: boolean }
  ): Promise<{ projects: Project[] }> {
    const qs = options?.includeArchived ? "?includeArchived=true" : "";
    const res = await this.fetchWithRetry(
      `/v1/workspaces/${encodeURIComponent(workspaceId)}/projects${qs}`
    );
    return (await res.json()) as { projects: Project[] };
  }

  /** Create a project in a workspace. */
  async createProject(workspaceId: string, request: CreateProjectRequest): Promise<Project> {
    const res = await this.fetchWithRetry(
      `/v1/workspaces/${encodeURIComponent(workspaceId)}/projects`,
      { method: "POST", body: JSON.stringify(request) }
    );
    return (await res.json()) as Project;
  }

  /** Get a project by ID. */
  async getProject(projectId: string): Promise<Project> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}`);
    return (await res.json()) as Project;
  }

  /** Update a project. */
  async updateProject(projectId: string, request: UpdateProjectRequest): Promise<Project> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}`, {
      method: "PUT",
      body: JSON.stringify(request),
    });
    return (await res.json()) as Project;
  }

  /**
   * Phase 149 — switch a project between Team and Private. Only the project's Lead can (403 `not_lead`; 409 `no_lead`
   * when a workspace admin still has to appoint one). Going Private keeps exactly `keep_user_ids` plus the Leads.
   */
  async setProjectVisibility(projectId: string, request: SetProjectVisibilityRequest): Promise<Project> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/visibility`, {
      method: "PUT",
      body: JSON.stringify(request),
    });
    return (await res.json()) as Project;
  }

  /** Phase 149 — who would lose access if the project went Private keeping only `keep_user_ids`. Changes nothing. */
  async previewProjectVisibility(projectId: string, request: SetProjectVisibilityRequest): Promise<ProjectVisibilityPreview> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/visibility/preview`, {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as ProjectVisibilityPreview;
  }

  /** Phase 149 — appoint a Lead (a workspace admin, or an existing Lead). The person must be in the project's workspace. */
  async appointProjectLead(projectId: string, userId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/lead`, {
      method: "POST",
      body: JSON.stringify({ user_id: userId }),
    });
  }

  /** Phase 149 — what deleting the project removes or moves, so a confirm step can say exactly what will happen. */
  async getProjectDeleteImpact(projectId: string): Promise<ProjectDeleteImpact> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/delete-impact`);
    return (await res.json()) as ProjectDeleteImpact;
  }

  /**
   * Delete a project (its Lead or a workspace admin). Its conversations move to "No project"; its folders, members,
   * project memory, artifacts and documents are deleted. Call `getProjectDeleteImpact` first to show what that is.
   */
  async deleteProject(projectId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}`, {
      method: "DELETE",
    });
  }

  /** Archive a project. */
  async archiveProject(projectId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/archive`, {
      method: "POST",
    });
  }

  /** Unarchive a project. */
  async unarchiveProject(projectId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/unarchive`, {
      method: "POST",
    });
  }

  /** List members of a project. */
  async listProjectMembers(projectId: string): Promise<{ members: ProjectMember[] }> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/members`);
    return (await res.json()) as { members: ProjectMember[] };
  }

  /** Add a member to a project (a workspace admin or the project's Lead). */
  async addProjectMember(projectId: string, request: AddProjectMemberRequest): Promise<void> {
    await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/members`, {
      method: "POST",
      body: JSON.stringify(request),
    });
  }

  /** Remove a member from a project (a workspace admin or the project's Lead). */
  async removeProjectMember(projectId: string, userId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/projects/${encodeURIComponent(projectId)}/members/${encodeURIComponent(userId)}`,
      { method: "DELETE" }
    );
  }

  /** Get project configuration. */
  async getProjectConfig(
    projectId: string,
    options?: { resolved?: boolean }
  ): Promise<{ config: Record<string, string> }> {
    const qs = options?.resolved ? "?resolved=true" : "";
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/config${qs}`);
    return (await res.json()) as { config: Record<string, string> };
  }

  /** Update project configuration. */
  async updateProjectConfig(projectId: string, values: Record<string, string>): Promise<void> {
    await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/config`, {
      method: "PUT",
      body: JSON.stringify(values),
    });
  }

  /** List session IDs in a project. */
  async listProjectSessions(projectId: string): Promise<{ sessions: string[] }> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/sessions`);
    return (await res.json()) as { sessions: string[] };
  }

  /** Get project usage stats. */
  async getProjectUsage(projectId: string): Promise<ProjectUsage> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/usage`);
    return (await res.json()) as ProjectUsage;
  }

  /** Get project memory entries. */
  async getProjectMemory(
    projectId: string,
    layer?: string
  ): Promise<{ memory: WorkspaceMemoryEntry[] }> {
    const qs = layer ? `?layer=${encodeURIComponent(layer)}` : "";
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/memory${qs}`);
    return (await res.json()) as { memory: WorkspaceMemoryEntry[] };
  }

  /** Add a project memory entry. It is shared with the project unless `is_private` is set. */
  async addProjectMemory(projectId: string, request: AddProjectMemoryRequest): Promise<WorkspaceMemoryEntry> {
    const res = await this.fetchWithRetry(`/v1/projects/${encodeURIComponent(projectId)}/memory`, {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as WorkspaceMemoryEntry;
  }

  /** Delete a project memory entry. */
  async deleteProjectMemory(projectId: string, memoryId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/projects/${encodeURIComponent(projectId)}/memory/${encodeURIComponent(memoryId)}`,
      { method: "DELETE" }
    );
  }

  // ── Teams ─────────────────────────────────────────────────────────────

  /** Create a team. */
  async createTeam(request: CreateTeamRequest): Promise<Team> {
    const { workspace_id, project_id, created_by, ...rest } = request;
    const res = await this.fetchWithRetry("/v1/teams", {
      method: "POST",
      body: JSON.stringify({ ...rest, workspaceId: workspace_id, projectId: project_id, createdBy: created_by }),
    });
    return (await res.json()) as Team;
  }

  /** List teams, optionally filtered by workspace. */
  async listTeams(workspaceId?: string): Promise<{ teams: Team[] }> {
    const qs = workspaceId ? `?workspaceId=${encodeURIComponent(workspaceId)}` : "";
    const res = await this.fetchWithRetry(`/v1/teams${qs}`);
    return (await res.json()) as { teams: Team[] };
  }

  /** Get a team by ID, including its members. */
  async getTeam(teamId: string): Promise<{ team: Team; members: TeamMember[] }> {
    const res = await this.fetchWithRetry(`/v1/teams/${encodeURIComponent(teamId)}`);
    return (await res.json()) as { team: Team; members: TeamMember[] };
  }

  /** Delete a team. */
  async deleteTeam(teamId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/teams/${encodeURIComponent(teamId)}`, {
      method: "DELETE",
    });
  }

  /** Add a member to a team. */
  async addTeamMember(teamId: string, request: AddTeamMemberRequest): Promise<AddTeamMemberResponse> {
    const { system_prompt, created_by, ...rest } = request;
    const res = await this.fetchWithRetry(`/v1/teams/${encodeURIComponent(teamId)}/members`, {
      method: "POST",
      body: JSON.stringify({ ...rest, systemPrompt: system_prompt, createdBy: created_by }),
    });
    return (await res.json()) as AddTeamMemberResponse;
  }

  /** List members of a team. */
  async listTeamMembers(teamId: string): Promise<{ members: TeamMember[] }> {
    const res = await this.fetchWithRetry(`/v1/teams/${encodeURIComponent(teamId)}/members`);
    return (await res.json()) as { members: TeamMember[] };
  }

  /** Remove one member from a team. */
  async removeTeamMember(teamId: string, memberId: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/teams/${encodeURIComponent(teamId)}/members/${encodeURIComponent(memberId)}`,
      { method: "DELETE" }
    );
  }

  /** Start a team run. */
  async runTeam(teamId: string, request: TeamRunRequest): Promise<TeamRunResponse> {
    const { user_id, lock_files, quality_gate, max_parallel, project_id, folder_id, ...rest } = request;
    const res = await this.fetchWithRetry(`/v1/teams/${encodeURIComponent(teamId)}/runs`, {
      method: "POST",
      body: JSON.stringify({
        ...rest,
        userId: user_id,
        lockFiles: lock_files,
        qualityGate: quality_gate,
        maxParallel: max_parallel,
        projectId: project_id,
        folderId: folder_id,
      }),
    });
    return (await res.json()) as TeamRunResponse;
  }

  /**
   * Update a team's run profile (Phase 78 Path 2).
   * PATCH-style: any field omitted (or set to null) keeps its current value.
   */
  async updateTeamProfile(teamId: string, request: UpdateTeamProfileRequest): Promise<{ team: Team }> {
    const res = await this.fetchWithRetry(`/v1/teams/${encodeURIComponent(teamId)}/profile`, {
      method: "PUT",
      body: JSON.stringify(request),
    });
    return (await res.json()) as { team: Team };
  }

  // ── Runs ──────────────────────────────────────────────────────────────

  /** Get a run by ID. */
  async getRun(runId: string): Promise<AgentRun> {
    const res = await this.fetchWithRetry(`/v1/runs/${encodeURIComponent(runId)}`);
    return (await res.json()) as AgentRun;
  }

  /** List runs with optional filters. */
  async listRuns(filter?: AgentRunFilter): Promise<{ runs: AgentRun[] }> {
    const params = new URLSearchParams();
    if (filter?.workspace_id) params.set("workspaceId", filter.workspace_id);
    if (filter?.user_id) params.set("userId", filter.user_id);
    if (filter?.team_id) params.set("teamId", filter.team_id);
    if (filter?.project_id) params.set("projectId", filter.project_id);
    if (filter?.member_id) params.set("memberId", filter.member_id);
    if (filter?.kind) params.set("kind", filter.kind);
    if (filter?.status) params.set("status", filter.status);
    if (filter?.limit !== undefined) params.set("limit", String(filter.limit));
    const qs = params.toString();
    const res = await this.fetchWithRetry(`/v1/runs${qs ? `?${qs}` : ""}`);
    return (await res.json()) as { runs: AgentRun[] };
  }

  // ── Workflows ─────────────────────────────────────────────────────────

  /** Create a workflow. */
  async createWorkflow(request: CreateWorkflowRequest): Promise<Workflow> {
    const res = await this.fetchWithRetry("/v1/workflows", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as Workflow;
  }

  /** List workflows with optional filters. */
  async listWorkflows(options?: {
    ownerUserId?: string;
    status?: string;
    limit?: number;
  }): Promise<{ workflows: Workflow[] }> {
    const params = new URLSearchParams();
    if (options?.ownerUserId) params.set("ownerUserId", options.ownerUserId);
    if (options?.status) params.set("status", options.status);
    if (options?.limit !== undefined) params.set("limit", String(options.limit));
    const qs = params.toString();
    const res = await this.fetchWithRetry(`/v1/workflows${qs ? `?${qs}` : ""}`);
    return (await res.json()) as { workflows: Workflow[] };
  }

  /** Get a workflow by ID. */
  async getWorkflow(workflowId: string): Promise<Workflow> {
    const res = await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}`);
    return (await res.json()) as Workflow;
  }

  /** Drive a workflow forward one engine cycle. */
  async runWorkflow(workflowId: string): Promise<Workflow> {
    const res = await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/run`, {
      method: "POST",
    });
    return (await res.json()) as Workflow;
  }

  /** Start the next cycle and return without waiting for it. Watch getWorkflow or getWorkflowProgress. */
  async startWorkflow(workflowId: string): Promise<void> {
    await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/run?wait=false`, {
      method: "POST",
    });
  }

  /** How far each step of the latest run has come, keyed by the step's index in the plan. */
  async getWorkflowProgress(workflowId: string): Promise<{ steps: Record<string, WorkflowStepProgress> }> {
    const res = await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/progress`);
    return (await res.json()) as { steps: Record<string, WorkflowStepProgress> };
  }

  /**
   * Create a workflow and have the model plan it, without running it (2.0). The workflow comes
   * back as "awaitingHuman" with its plan in plan_json; edit it with saveWorkflowPlan, then
   * runWorkflow runs that exact plan.
   */
  async planWorkflow(request: GenerateWorkflowPlanRequest): Promise<Workflow> {
    const res = await this.fetchWithRetry("/v1/workflows/plan", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as Workflow;
  }

  /** Replace a workflow's plan with edited steps (2.0). Fails with 409 once the workflow has run. */
  async saveWorkflowPlan(workflowId: string, steps: WorkflowPlanStep[]): Promise<Workflow> {
    const res = await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/plan`, {
      method: "PUT",
      body: JSON.stringify({ steps }),
    });
    return (await res.json()) as Workflow;
  }

  /** Cancel a workflow that hasn't finished (2.0). Fails with 409 if it already completed, failed or was cancelled. */
  async cancelWorkflow(workflowId: string): Promise<Workflow> {
    const res = await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/cancel`, {
      method: "POST",
    });
    return (await res.json()) as Workflow;
  }

  /** Make one of your workflows private or public (owner only). */
  async setWorkflowPrivacy(workflowId: string, isPrivate: boolean): Promise<void> {
    await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/privacy`, {
      method: "PATCH",
      body: JSON.stringify({ isPrivate }),
    });
  }

  /** Get the full event journal for a workflow. */
  async getWorkflowEvents(workflowId: string): Promise<{ events: WorkflowEvent[] }> {
    const res = await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/events`);
    return (await res.json()) as { events: WorkflowEvent[] };
  }

  /** Export a workflow as markdown or JSON. */
  async exportWorkflow(workflowId: string, format: "markdown" | "json" = "markdown"): Promise<string> {
    if (!ALLOWED_EXPORT_FORMATS.includes(format)) {
      throw new Error(
        `Invalid export format "${format}". Allowed: ${ALLOWED_EXPORT_FORMATS.join(", ")}`
      );
    }
    const qs = format === "json" ? `?format=${encodeURIComponent(format)}` : "";
    const res = await this.fetchWithRetry(`/v1/workflows/${encodeURIComponent(workflowId)}/export${qs}`);
    return res.text();
  }

  // ── Swarm ─────────────────────────────────────────────────────────────

  /**
   * Run a swarm and stream events via SSE (POST /v1/swarm).
   *
   * The server emits SSE messages of the form `event: <type>\ndata: <json>`.
   * This method parses both fields and dispatches them through
   * {@link SwarmStreamCallbacks}. The `event` field for swarm events is the
   * C# record type name (e.g. `"PlanCreated"`, `"TaskStarted"`); the special
   * events `"plan"` (dry runs), `"result"` (final swarm result), and
   * `"error"` are also emitted.
   *
   * NOTE: This SSE wire format uses PascalCase property names because the
   * server serialises swarm events with no naming policy. The shape of the
   * `data` payload mirrors {@link SwarmEvent} / {@link SwarmResult} but with
   * the property casing flipped to PascalCase.
   */
  async runSwarm(
    request: SwarmRunRequest,
    callbacks: SwarmStreamCallbacks
  ): Promise<void> {
    const res = await this.fetchWithRetry("/v1/swarm", {
      method: "POST",
      body: JSON.stringify(request),
    });
    try {
      for await (const evt of parseTaggedSseStream(res)) {
        try { await callbacks.onEvent?.(evt); } catch { /* callback error — non-fatal */ }
        if (evt.event === "result") {
          try { await callbacks.onResult?.(evt.data); } catch { /* non-fatal */ }
        } else if (evt.event === "error") {
          try { await callbacks.onServerError?.(evt.data); } catch { /* non-fatal */ }
        }
      }
      await callbacks.onComplete?.();
    } catch (err) {
      await callbacks.onError?.(
        err instanceof Error ? err : new Error(String(err))
      );
    }
  }

  /** The defaults a swarm runs with. */
  async getSwarmConfig(): Promise<SwarmConfig> {
    const res = await this.fetchWithRetry("/v1/swarm/config");
    return (await res.json()) as SwarmConfig;
  }

  /** Save the swarm defaults (admin only). Fields left out go back to the built-in defaults. */
  async updateSwarmConfig(config: Partial<SwarmConfig>): Promise<SwarmConfig> {
    const res = await this.fetchWithRetry("/v1/swarm/config", {
      method: "PUT",
      body: JSON.stringify(config),
    });
    return (await res.json()) as SwarmConfig;
  }

  /** Get swarm result by ID. */
  async getSwarm(swarmId: string): Promise<SwarmResult> {
    const res = await this.fetchWithRetry(`/v1/swarm/${encodeURIComponent(swarmId)}`);
    return (await res.json()) as SwarmResult;
  }

  /** Replay events for a swarm session. */
  async getSwarmEvents(swarmId: string): Promise<SwarmEvent[]> {
    const res = await this.fetchWithRetry(`/v1/swarm/${encodeURIComponent(swarmId)}/events`);
    return (await res.json()) as SwarmEvent[];
  }

  /** List swarm sessions with optional filters. */
  async listSwarmSessions(options?: {
    workspace_id?: string;
    project_id?: string;
    limit?: number;
  }): Promise<string[]> {
    const params = new URLSearchParams();
    if (options?.workspace_id) params.set("workspace_id", options.workspace_id);
    if (options?.project_id) params.set("project_id", options.project_id);
    if (options?.limit !== undefined) params.set("limit", String(options.limit));
    const qs = params.toString();
    const res = await this.fetchWithRetry(`/v1/swarm/sessions${qs ? `?${qs}` : ""}`);
    return (await res.json()) as string[];
  }

  // ── Engine ────────────────────────────────────────────────────────────

  /** Get the full trace for an engine run. */
  async getEngineTrace(runtimeRunId: string): Promise<{ runtime_run_id: string; entries: RuntimeTraceEntry[] }> {
    const res = await this.fetchWithRetry(`/v1/engine/runs/${encodeURIComponent(runtimeRunId)}/trace`);
    return (await res.json()) as { runtime_run_id: string; entries: RuntimeTraceEntry[] };
  }

  /** List engine runs that crashed mid-step. */
  async listInFlightRuns(): Promise<{ runtime_run_ids: string[] }> {
    const res = await this.fetchWithRetry("/v1/engine/runs/in-flight");
    return (await res.json()) as { runtime_run_ids: string[] };
  }

  /** Recover crashed engine runs. */
  async recoverEngineRuns(): Promise<{ recovered: string[] }> {
    const res = await this.fetchWithRetry("/v1/engine/runs/recover", { method: "POST" });
    return (await res.json()) as { recovered: string[] };
  }

  /** Delete all trace rows for an engine run. */
  async deleteEngineRun(runtimeRunId: string): Promise<{ runtime_run_id: string; deleted_rows: number }> {
    const res = await this.fetchWithRetry(`/v1/engine/runs/${encodeURIComponent(runtimeRunId)}`, {
      method: "DELETE",
    });
    return (await res.json()) as { runtime_run_id: string; deleted_rows: number };
  }

  // ── Evals ─────────────────────────────────────────────────────────────

  /** List available eval suites. */
  async listEvals(): Promise<EvalSuite[]> {
    const res = await this.fetchWithRetry("/v1/evals");
    return (await res.json()) as EvalSuite[];
  }

  /** Get eval history for a suite. */
  async getEvalHistory(suiteName: string): Promise<EvalReportSummary[]> {
    const res = await this.fetchWithRetry(`/v1/evals/${encodeURIComponent(suiteName)}/history`);
    return (await res.json()) as EvalReportSummary[];
  }

  /** Run an eval suite. */
  async runEval(request: EvalRunRequest): Promise<EvalRunResponse> {
    const res = await this.fetchWithRetry("/v1/evals/run", {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as EvalRunResponse;
  }

  // ── Artifacts ─────────────────────────────────────────────────────────

  /** List artifacts with optional scope filters. */
  async listArtifacts(scope?: ArtifactScope): Promise<{ artifacts: ArtifactEntry[]; count: number }> {
    const params = new URLSearchParams();
    if (scope?.workspace_id) params.set("workspace_id", scope.workspace_id);
    if (scope?.project_id) params.set("project_id", scope.project_id);
    if (scope?.run_id) params.set("run_id", scope.run_id);
    const qs = params.toString();
    const res = await this.fetchWithRetry(`/v1/artifacts${qs ? `?${qs}` : ""}`);
    return (await res.json()) as { artifacts: ArtifactEntry[]; count: number };
  }

  /**
   * Download a single artifact file as a fetch {@link Response}.
   *
   * The body is a binary stream (or text, depending on content type). Use
   * `await res.arrayBuffer()`, `await res.blob()`, or `await res.text()` to
   * consume it. The `Content-Type` and `Content-Disposition` headers from
   * the server are preserved on the returned response.
   */
  async getArtifact(
    runId: string,
    path: string,
    scope?: { workspace_id?: string; project_id?: string }
  ): Promise<Response> {
    const params = new URLSearchParams();
    if (scope?.workspace_id) params.set("workspace_id", scope.workspace_id);
    if (scope?.project_id) params.set("project_id", scope.project_id);
    const qs = params.toString();
    // Encode each path segment but keep the slashes for the catch-all route.
    const encodedPath = path
      .split("/")
      .map(encodeURIComponent)
      .join("/");
    return this.fetchWithRetry(
      `/v1/artifacts/${encodeURIComponent(runId)}/${encodedPath}${qs ? `?${qs}` : ""}`
    );
  }

  /** Download a run's artifacts as a .zip. */
  async downloadArtifactsZip(runId: string, scope?: { workspace_id?: string; project_id?: string }): Promise<Response> {
    const params = new URLSearchParams();
    if (scope?.workspace_id) params.set("workspace_id", scope.workspace_id);
    if (scope?.project_id) params.set("project_id", scope.project_id);
    const qs = params.toString();
    return this.fetchWithRetry(`/v1/artifacts/${encodeURIComponent(runId)}.zip${qs ? `?${qs}` : ""}`);
  }

  /** Delete all artifacts for a run. */
  async deleteArtifacts(runId: string, scope?: ArtifactScope): Promise<void> {
    const params = new URLSearchParams();
    if (scope?.workspace_id) params.set("workspace_id", scope.workspace_id);
    if (scope?.project_id) params.set("project_id", scope.project_id);
    const qs = params.toString();
    await this.fetchWithRetry(`/v1/artifacts/${encodeURIComponent(runId)}${qs ? `?${qs}` : ""}`, {
      method: "DELETE",
    });
  }

  // ── Tool Registry ─────────────────────────────────────────────────────

  /** List all registered tools. */
  async listTools(): Promise<{ tools: ToolDefinition[]; count: number }> {
    const res = await this.fetchWithRetry("/v1/tools");
    return (await res.json()) as { tools: ToolDefinition[]; count: number };
  }

  /** Get a tool by name. */
  async getTool(name: string): Promise<ToolDefinition> {
    const res = await this.fetchWithRetry(`/v1/tools/${encodeURIComponent(name)}`);
    return (await res.json()) as ToolDefinition;
  }

  // ── Skill Registry ────────────────────────────────────────────────────

  /** List all registered skills. */
  async listSkills(): Promise<{ skills: SkillSummary[]; count: number }> {
    const res = await this.fetchWithRetry("/v1/skills");
    return (await res.json()) as { skills: SkillSummary[]; count: number };
  }

  /** Get a skill by name (includes body). */
  async getSkill(name: string): Promise<SkillDetail> {
    const res = await this.fetchWithRetry(`/v1/skills/${encodeURIComponent(name)}`);
    return (await res.json()) as SkillDetail;
  }

  // ── Library ───────────────────────────────────────────────────────────
  // Every call acts in the workspace given, or your own when none is.

  /** What you can see in the Library. */
  async listLibrary(workspaceId?: string): Promise<{ items: LibraryItem[] }> {
    const res = await this.fetchWithRetry(inWorkspace("/v1/library", workspaceId));
    return (await res.json()) as { items: LibraryItem[] };
  }

  /** Your role in the workspace, and the projects you can see (true where you can add). */
  async getLibraryViewer(workspaceId?: string): Promise<LibraryViewer> {
    const res = await this.fetchWithRetry(inWorkspace("/v1/library/viewer", workspaceId));
    return (await res.json()) as LibraryViewer;
  }

  /** The text agents read from an item. */
  async getLibraryText(itemId: string, workspaceId?: string): Promise<{ text: string }> {
    const res = await this.fetchWithRetry(inWorkspace(`/v1/library/${encodeURIComponent(itemId)}/text`, workspaceId));
    return (await res.json()) as { text: string };
  }

  /** Write a page. */
  async addLibraryPage(page: LibraryPageInput, workspaceId?: string): Promise<LibraryItem> {
    const res = await this.fetchWithRetry(inWorkspace("/v1/library/pages", workspaceId), {
      method: "POST",
      body: JSON.stringify(page),
    });
    return (await res.json()) as LibraryItem;
  }

  /** Add a document (up to 25 MB). */
  async addLibraryDocument(
    fileName: string,
    content: Blob | ArrayBuffer | Uint8Array,
    options: LibraryPlaceInput = {},
    workspaceId?: string
  ): Promise<LibraryItem> {
    const path = withQuery("/v1/library/documents", {
      file_name: fileName,
      scope: options.scope,
      project_id: options.project_id,
      workspace_id: workspaceId,
    });
    const res = await this.fetchWithRetry(path, fileUpload("POST", content));
    return (await res.json()) as LibraryItem;
  }

  /** Put a new file in place of a document. */
  async replaceLibraryDocument(
    itemId: string,
    fileName: string,
    content: Blob | ArrayBuffer | Uint8Array,
    workspaceId?: string
  ): Promise<LibraryItem> {
    const path = withQuery(`/v1/library/${encodeURIComponent(itemId)}/content`, {
      file_name: fileName,
      workspace_id: workspaceId,
    });
    const res = await this.fetchWithRetry(path, fileUpload("PUT", content));
    return (await res.json()) as LibraryItem;
  }

  /** Rename an item, or change its text, who can use it or when agents use it. */
  async updateLibraryItem(itemId: string, change: Partial<LibraryPageInput>, workspaceId?: string): Promise<LibraryItem> {
    const res = await this.fetchWithRetry(inWorkspace(`/v1/library/${encodeURIComponent(itemId)}`, workspaceId), {
      method: "PATCH",
      body: JSON.stringify(change),
    });
    return (await res.json()) as LibraryItem;
  }

  async removeLibraryItem(itemId: string, workspaceId?: string): Promise<void> {
    await this.fetchWithRetry(inWorkspace(`/v1/library/${encodeURIComponent(itemId)}`, workspaceId), { method: "DELETE" });
  }

  // ── Team skills ───────────────────────────────────────────────────────

  async listTeamSkills(workspaceId?: string): Promise<{ skills: TeamSkill[]; git_admins_only: boolean }> {
    const res = await this.fetchWithRetry(inWorkspace("/v1/team-skills", workspaceId));
    return (await res.json()) as { skills: TeamSkill[]; git_admins_only: boolean };
  }

  async getTeamSkill(skillId: string, workspaceId?: string): Promise<TeamSkillDetail> {
    const res = await this.fetchWithRetry(inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}`, workspaceId));
    return (await res.json()) as TeamSkillDetail;
  }

  /** The skill's files as a zip. */
  async exportTeamSkill(skillId: string, workspaceId?: string): Promise<ArrayBuffer> {
    const res = await this.fetchWithRetry(
      inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}/export`, workspaceId)
    );
    return res.arrayBuffer();
  }

  /** Add a skill written here (name, description, instructions) or as a whole SKILL.md. */
  async addTeamSkill(skill: TeamSkillInput, workspaceId?: string): Promise<TeamSkill> {
    const res = await this.fetchWithRetry(inWorkspace("/v1/team-skills", workspaceId), {
      method: "POST",
      body: JSON.stringify(skill),
    });
    return (await res.json()) as TeamSkill;
  }

  /** Add a skill folder as a zip (up to 5 MB). */
  async uploadTeamSkill(
    zip: Blob | ArrayBuffer | Uint8Array,
    options: LibraryPlaceInput = {},
    workspaceId?: string
  ): Promise<TeamSkill> {
    const path = withQuery("/v1/team-skills/zip", {
      scope: options.scope,
      project_id: options.project_id,
      workspace_id: workspaceId,
    });
    const res = await this.fetchWithRetry(path, fileUpload("POST", zip));
    return (await res.json()) as TeamSkill;
  }

  /** Look at the skills in a Git repository before importing. */
  async findGitSkills(address: string, workspaceId?: string): Promise<GitSkillFind> {
    const res = await this.fetchWithRetry(inWorkspace("/v1/team-skills/git/find", workspaceId), {
      method: "POST",
      body: JSON.stringify({ address }),
    });
    return (await res.json()) as GitSkillFind;
  }

  /** Import the chosen paths at the commit you looked at. */
  async importGitSkills(
    request: LibraryPlaceInput & { address: string; commit: string; paths: string[] },
    workspaceId?: string
  ): Promise<{ skills: TeamSkill[] }> {
    const res = await this.fetchWithRetry(inWorkspace("/v1/team-skills/git/import", workspaceId), {
      method: "POST",
      body: JSON.stringify(request),
    });
    return (await res.json()) as { skills: TeamSkill[] };
  }

  /** Make your own copy of a skill. */
  async copyTeamSkill(skillId: string, workspaceId?: string): Promise<TeamSkill> {
    const res = await this.fetchWithRetry(
      inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}/copy`, workspaceId),
      { method: "POST" }
    );
    return (await res.json()) as TeamSkill;
  }

  async updateTeamSkill(
    skillId: string,
    change: LibraryPlaceInput & { skill_md?: string; use?: "added" | "fits" },
    workspaceId?: string
  ): Promise<TeamSkill> {
    const res = await this.fetchWithRetry(inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}`, workspaceId), {
      method: "PATCH",
      body: JSON.stringify(change),
    });
    return (await res.json()) as TeamSkill;
  }

  /** Allow or stop a skill's scripts (admin only). */
  async setTeamSkillScripts(skillId: string, allowed: boolean, workspaceId?: string): Promise<TeamSkill> {
    const res = await this.fetchWithRetry(
      inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}/scripts`, workspaceId),
      { method: "PUT", body: JSON.stringify({ allowed }) }
    );
    return (await res.json()) as TeamSkill;
  }

  /** What an update from Git would change, or null when there is none. */
  async checkTeamSkillUpdate(skillId: string, workspaceId?: string): Promise<TeamSkillUpdate | null> {
    const res = await this.fetchWithRetry(
      inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}/update`, workspaceId)
    );
    return res.status === 204 ? null : ((await res.json()) as TeamSkillUpdate);
  }

  async applyTeamSkillUpdate(skillId: string, commit: string, workspaceId?: string): Promise<TeamSkill> {
    const res = await this.fetchWithRetry(
      inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}/update`, workspaceId),
      { method: "POST", body: JSON.stringify({ commit }) }
    );
    return (await res.json()) as TeamSkill;
  }

  async removeTeamSkill(skillId: string, workspaceId?: string): Promise<void> {
    await this.fetchWithRetry(inWorkspace(`/v1/team-skills/${encodeURIComponent(skillId)}`, workspaceId), {
      method: "DELETE",
    });
  }

  /** Whether only admins can import from Git. */
  async setTeamSkillSettings(gitAdminsOnly: boolean, workspaceId?: string): Promise<void> {
    await this.fetchWithRetry(inWorkspace("/v1/team-skills-settings", workspaceId), {
      method: "PUT",
      body: JSON.stringify({ git_admins_only: gitAdminsOnly }),
    });
  }

  /** The skills a chat carries, and the team skills it could. */
  async getSessionSkills(sessionId: string, workspaceId?: string): Promise<{ skills: string[]; available: TeamSkill[] }> {
    const res = await this.fetchWithRetry(
      inWorkspace(`/v1/sessions/${encodeURIComponent(sessionId)}/skills`, workspaceId)
    );
    return (await res.json()) as { skills: string[]; available: TeamSkill[] };
  }

  /** Set a chat's skills: team skill ids, or `builtin:name`. */
  async setSessionSkills(sessionId: string, skills: string[]): Promise<void> {
    await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}/skills`, {
      method: "PUT",
      body: JSON.stringify({ skills }),
    });
  }

  // ── Agent Templates ───────────────────────────────────────────────────

  /** List the agents, with their definitions. */
  async listAgents(): Promise<{ agents: AgentDefinition[] }> {
    const res = await this.fetchWithRetry("/v1/agents");
    return (await res.json()) as { agents: AgentDefinition[] };
  }

  async getAgent(name: string): Promise<AgentDefinition> {
    const res = await this.fetchWithRetry(`/v1/agents/${encodeURIComponent(name)}`);
    return (await res.json()) as AgentDefinition;
  }

  /** Add an agent. Admins only. */
  async createAgent(agent: AgentDefinitionInput): Promise<AgentDefinition> {
    const res = await this.fetchWithRetry("/v1/agents", { method: "POST", body: JSON.stringify(agent) });
    return (await res.json()) as AgentDefinition;
  }

  /** Change an agent. Admins only. */
  async updateAgent(name: string, agent: AgentDefinitionInput): Promise<AgentDefinition> {
    const res = await this.fetchWithRetry(`/v1/agents/${encodeURIComponent(name)}`, {
      method: "PUT",
      body: JSON.stringify(agent),
    });
    return (await res.json()) as AgentDefinition;
  }

  /** Remove an agent, or the changes made to a built-in one. Admins only. */
  async deleteAgent(name: string): Promise<void> {
    await this.fetchWithRetry(`/v1/agents/${encodeURIComponent(name)}`, { method: "DELETE" });
  }

  /** Run one agent on one prompt and wait for its answer. */
  async runAgent(name: string, prompt: string, options?: RunAgentOptions): Promise<AgentRunResult> {
    const res = await this.fetchWithRetry(`/v1/agents/${encodeURIComponent(name)}/runs`, {
      method: "POST",
      body: JSON.stringify({
        prompt,
        project_id: options?.project_id,
        folder_id: options?.folder_id,
        ask: options?.onAsk !== undefined,
      }),
    });

    let runId = "";
    for await (const chunk of parseSSEStream(res)) {
      const happened = chunk.sovrant;
      if (happened?.event === "run_started") {
        runId = happened.run_id ?? "";
      } else if (happened?.event === "ask" && happened.ask) {
        // Not awaited: the stream carries on while the person decides.
        Promise.resolve(options?.onAsk?.(happened.ask, runId)).catch(() => { /* callback error — non-fatal */ });
      } else if (happened?.event === "run_finished") {
        return {
          run_id: runId,
          success: happened.error === undefined || happened.error === null,
          output: chunk.choices?.[0]?.delta?.content ?? "",
          error: happened.error ?? undefined,
        };
      }
    }

    return { run_id: runId, success: false, output: "", error: "The server stopped answering before the run ended." };
  }

  /** List all agent templates. */
  async listAgentTemplates(): Promise<{ templates: AgentTemplateSummary[]; count: number }> {
    const res = await this.fetchWithRetry("/v1/agents/templates");
    return (await res.json()) as { templates: AgentTemplateSummary[]; count: number };
  }

  /** Get an agent template by name. */
  async getAgentTemplate(name: string): Promise<AgentTemplateDetail> {
    const res = await this.fetchWithRetry(`/v1/agents/templates/${encodeURIComponent(name)}`);
    return (await res.json()) as AgentTemplateDetail;
  }

  // ── Command Center ────────────────────────────────────────────────────

  /**
   * Get the current Command Center cockpit state (GET /v1/command-center/state).
   * Returns active workflows, team runs, agent runs, sessions, and a flat row list.
   * Non-admin callers are automatically scoped to their own identity on the server.
   */
  async getCommandCenterState(options?: {
    ownerUserId?: string;
  }): Promise<CommandCenterState> {
    const params = new URLSearchParams();
    if (options?.ownerUserId) params.set("owner_user_id", options.ownerUserId);
    const qs = params.toString();
    const res = await this.fetchWithRetry(`/v1/command-center/state${qs ? `?${qs}` : ""}`);
    return (await res.json()) as CommandCenterState;
  }

  // ── MCP Servers ───────────────────────────────────────────────────────

  /** List configured MCP servers with their connection state (GET /v1/mcp/servers). */
  async listMcpServers(): Promise<{ servers: McpServerEntry[] }> {
    const res = await this.fetchWithRetry("/v1/mcp/servers");
    return (await res.json()) as { servers: McpServerEntry[] };
  }

  /** Retry connecting to an MCP server now (admin; 2.0). Returns its new status. */
  async retryMcpServer(name: string): Promise<McpServerEntry> {
    const res = await this.fetchWithRetry(`/v1/mcp/servers/${encodeURIComponent(name)}/retry`, {
      method: "POST",
    });
    return (await res.json()) as McpServerEntry;
  }

  // ── Privacy ───────────────────────────────────────────────────────────

  /** Make one of your conversations private or public (owner only). */
  async setSessionPrivacy(sessionId: string, isPrivate: boolean): Promise<void> {
    await this.fetchWithRetry(`/v1/sessions/${encodeURIComponent(sessionId)}/privacy`, {
      method: "PATCH",
      body: JSON.stringify({ isPrivate }),
    });
  }

  /** Make one of your agent runs private or public (owner only). */
  async setAgentRunPrivacy(runId: string, isPrivate: boolean): Promise<void> {
    await this.fetchWithRetry(`/v1/agent-runs/${encodeURIComponent(runId)}/privacy`, {
      method: "PATCH",
      body: JSON.stringify({ isPrivate }),
    });
  }

  // ── Knowledge Authoring ───────────────────────────────────────────────

  /**
   * Get the raw markdown source of a knowledge entry for editor pre-load.
   * `kind` is one of `"skills"`, `"documents"`, or `"tools"`.
   */
  async getKnowledgeSource(kind: string, slug: string): Promise<string> {
    const res = await this.fetchWithRetry(
      `/v1/knowledge/${encodeURIComponent(kind)}/${encodeURIComponent(slug)}/source`
    );
    return res.text();
  }

  /**
   * Save a knowledge entry as markdown (admin only).
   * Built-in entries are copy-on-write to the user tier.
   */
  async saveKnowledge(
    kind: string,
    slug: string,
    markdown: string
  ): Promise<KnowledgeSaveResponse> {
    const res = await this.fetchWithRetry(
      `/v1/knowledge/${encodeURIComponent(kind)}/${encodeURIComponent(slug)}`,
      {
        method: "POST",
        body: markdown,
        headers: { "Content-Type": "text/markdown; charset=utf-8" },
      }
    );
    return (await res.json()) as KnowledgeSaveResponse;
  }

  /**
   * Delete a user-tier knowledge entry (admin only).
   * Built-in entries remain readable; only user-tier overrides are deleted.
   */
  async deleteKnowledge(kind: string, slug: string): Promise<void> {
    await this.fetchWithRetry(
      `/v1/knowledge/${encodeURIComponent(kind)}/${encodeURIComponent(slug)}`,
      { method: "DELETE" }
    );
  }

  // ── Internal ──────────────────────────────────────────────────────────

  private buildRequest(
    message: string,
    stream: boolean,
    options?: ChatCallOptions
  ): ChatCompletionRequest {
    const messages: ChatMessage[] = [{ role: "user", content: message }];
    return {
      model: options?.model ?? this.model,
      messages,
      stream,
      session_id: options?.sessionId ?? this.sessionId,
      files: options?.files,
      // Only a streamed turn can wait for an answer.
      ask: stream ? options?.ask : undefined,
    };
  }

  /** Resolve per-request LLM credential headers (per-call options override constructor defaults). */
  private buildLlmHeaders(
    options?: ChatCallOptions
  ): Record<string, string> {
    const headers: Record<string, string> = {};
    const llmApiKey = options?.llmApiKey ?? this.llmApiKey;
    const llmBaseUrl = options?.llmBaseUrl ?? this.llmBaseUrl;
    if (llmApiKey !== undefined) headers["X-LLM-Api-Key"] = llmApiKey;
    if (llmBaseUrl !== undefined) headers["X-LLM-Base-Url"] = llmBaseUrl;
    return headers;
  }

  private async fetchWithRetry(
    path: string,
    init?: RequestInit
  ): Promise<Response> {
    const url = `${this.baseUrl}${path}`;
    const extraHeaders = init?.headers as Record<string, string> | undefined;
    const headers: Record<string, string> = {
      Authorization: `Bearer ${this.token}`,
      ...extraHeaders,
    };
    // Set Content-Type to JSON when there is a body, unless the caller already
    // specified a content type (e.g. text/markdown for knowledge saves).
    // A form sets its own type, with the boundary between its parts.
    const isForm = typeof FormData !== "undefined" && init?.body instanceof FormData;
    if (init?.body !== undefined && !isForm && !headers["Content-Type"]) {
      headers["Content-Type"] = "application/json";
    }

    let lastError: Error | undefined;

    for (let attempt = 0; attempt <= this.maxRetries; attempt++) {
      const controller = new AbortController();
      const timeoutId = setTimeout(() => controller.abort(), this.timeoutMs);

      try {
        const res = await fetch(url, {
          ...init,
          headers,
          signal: controller.signal,
        });

        clearTimeout(timeoutId);

        // Retry on 429 and 5xx.
        if (
          (res.status === 429 || res.status >= 500) &&
          attempt < this.maxRetries
        ) {
          await sleep(retryDelay(attempt));
          continue;
        }

        if (!res.ok) {
          const body = await res.text().catch(() => "");
          if (res.status === 429) throw new SovrantRateLimitError(body, url);
          if (res.status === 401 || res.status === 403) throw new SovrantAuthError(res.status, body, url);
          throw new SovrantApiError(res.status, body, url);
        }

        return res;
      } catch (err) {
        clearTimeout(timeoutId);

        if (err instanceof SovrantApiError) throw err;

        // AbortController fires on timeout
        if (err instanceof DOMException && err.name === "AbortError") {
          lastError = new SovrantTimeoutError(url, this.timeoutMs);
          if (attempt < this.maxRetries) {
            await sleep(retryDelay(attempt));
            continue;
          }
          break;
        }

        lastError = err instanceof Error ? err : new Error(String(err));
        if (attempt < this.maxRetries) {
          await sleep(retryDelay(attempt));
        }
      }
    }

    throw lastError ?? new Error(`Request to ${url} failed after retries.`);
  }
}

// ── Errors ──────────────────────────────────────────────────────────────

/** Maximum length of response body included in error messages to avoid leaking server internals. */
const MAX_ERROR_BODY_LENGTH = 256;

/** Error thrown when the Sovrant API returns a non-OK response. */
export class SovrantApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly body: string,
    public readonly url: string
  ) {
    const truncated =
      body.length > MAX_ERROR_BODY_LENGTH
        ? body.slice(0, MAX_ERROR_BODY_LENGTH) + "…"
        : body;
    super(`Sovrant API error ${status} from ${url}: ${truncated}`);
    this.name = "SovrantApiError";
  }
}

/** Error thrown on 401/403 authentication failures. */
export class SovrantAuthError extends SovrantApiError {
  constructor(status: number, body: string, url: string) {
    super(status, body, url);
    this.name = "SovrantAuthError";
  }
}

/** Error thrown on 429 rate limit responses. */
export class SovrantRateLimitError extends SovrantApiError {
  constructor(body: string, url: string) {
    super(429, body, url);
    this.name = "SovrantRateLimitError";
  }
}

/** Error thrown when a request times out. */
export class SovrantTimeoutError extends Error {
  constructor(
    public readonly url: string,
    public readonly timeoutMs: number
  ) {
    super(`Request to ${url} timed out after ${timeoutMs}ms`);
    this.name = "SovrantTimeoutError";
  }
}

// ── Helpers ─────────────────────────────────────────────────────────────

/** Maximum SSE buffer size for tagged streams (1 MB). */
const TAGGED_SSE_MAX_BUFFER = 1 * 1024 * 1024;

/** Per-read timeout for tagged SSE streams (5 minutes). */
const TAGGED_SSE_READ_TIMEOUT_MS = 5 * 60 * 1000;

/**
 * Parse an SSE stream that uses both `event:` and `data:` lines (e.g. swarm).
 * Yields an object per fully-formed event with the event type and parsed JSON.
 * Stops on `data: [DONE]`.
 */
async function* parseTaggedSseStream(
  response: Response
): AsyncGenerator<SwarmSseEvent> {
  const reader = response.body?.getReader();
  if (!reader) throw new Error("Response body is not readable.");

  const decoder = new TextDecoder();
  let buffer = "";

  try {
    while (true) {
      const readPromise = reader.read();
      const timeout = new Promise<never>((_, reject) =>
        setTimeout(() => reject(new Error("SSE read timed out")), TAGGED_SSE_READ_TIMEOUT_MS)
      );
      const { done, value } = await Promise.race([readPromise, timeout]);
      if (done) break;

      buffer += decoder.decode(value, { stream: true });

      if (buffer.length > TAGGED_SSE_MAX_BUFFER) {
        throw new Error(
          `SSE buffer exceeded maximum size of ${TAGGED_SSE_MAX_BUFFER} bytes.`
        );
      }

      const parts = buffer.split("\n\n");
      buffer = parts.pop() ?? "";

      for (const part of parts) {
        let eventType = "message";
        let dataLine: string | undefined;
        for (const rawLine of part.split("\n")) {
          const line = rawLine.trimEnd();
          if (line.startsWith("event: ")) {
            eventType = line.slice("event: ".length).trim();
          } else if (line.startsWith("data: ")) {
            dataLine = (dataLine ?? "") + line.slice("data: ".length);
          }
        }
        if (dataLine === undefined) continue;
        if (dataLine === "[DONE]") return;
        try {
          const parsed = JSON.parse(dataLine, (key, value) => {
            if (key === "__proto__" || key === "constructor" || key === "prototype") {
              return undefined;
            }
            return value as unknown;
          }) as unknown;
          yield { event: eventType, data: parsed };
        } catch {
          // Skip malformed event silently.
        }
      }
    }
  } finally {
    reader.releaseLock();
  }
}

/** Exponential backoff with jitter to prevent thundering herd. */
function retryDelay(attempt: number): number {
  const base = BASE_RETRY_DELAYS[attempt] ?? 4000;
  // Add ±25% jitter
  const jitter = base * 0.25 * (Math.random() * 2 - 1);
  return Math.max(0, Math.round(base + jitter));
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}
