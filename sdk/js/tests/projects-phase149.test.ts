import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { SovrantClient, SovrantApiError } from "../src/client.js";

/** Phase 149 — projects (Team/Private, Lead, delete impact) and moving a conversation between projects. */
describe("SovrantClient — projects and folders (Phase 149)", () => {
  const fetchMock = vi.fn();
  let client: SovrantClient;

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal("fetch", fetchMock);
    client = new SovrantClient({ baseUrl: "http://localhost:5200", token: "t", maxRetries: 0 });
  });
  afterEach(() => vi.unstubAllGlobals());

  const ok = (body: unknown = {}, status = 200) =>
    new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });
  const lastCall = () => {
    const [url, init] = fetchMock.mock.calls.at(-1)!;
    return { url: String(url), method: init?.method ?? "GET", body: init?.body ? JSON.parse(String(init.body)) : undefined };
  };

  it("creates a folder inside a project", async () => {
    fetchMock.mockResolvedValue(ok({ folder_id: "f1", project_id: "p1" }));
    const folder = await client.createSessionFolder({ name: "Research", project_id: "p1" });
    expect(lastCall()).toMatchObject({ url: "http://localhost:5200/v1/session-folders", method: "POST", body: { name: "Research", project_id: "p1" } });
    expect(folder.project_id).toBe("p1");
  });

  it("creates a private project", async () => {
    fetchMock.mockResolvedValue(ok({ project_id: "p1", visibility: "Private" }, 201));
    const project = await client.createProject("ws1", { name: "Billing", slug: "billing", visibility: "private" });
    expect(lastCall().body).toMatchObject({ visibility: "private" });
    expect(project.visibility).toBe("Private");
  });

  it("switches visibility, keeping the chosen people", async () => {
    fetchMock.mockResolvedValue(ok({ project_id: "p1", visibility: "Private" }));
    await client.setProjectVisibility("p1", { visibility: "private", keep_user_ids: ["sam@example.com"] });
    expect(lastCall()).toMatchObject({
      url: "http://localhost:5200/v1/projects/p1/visibility",
      method: "PUT",
      body: { visibility: "private", keep_user_ids: ["sam@example.com"] },
    });
  });

  it("surfaces 'not_lead' as an API error carrying the code", async () => {
    fetchMock.mockResolvedValue(ok({ error: "Only the project's Lead can change who can open it.", code: "not_lead" }, 403));
    const err = await client.setProjectVisibility("p1", { visibility: "team" }).catch((e) => e);
    expect(err).toBeInstanceOf(SovrantApiError);
    expect(JSON.parse((err as SovrantApiError).body).code).toBe("not_lead");
  });

  it("previews who would lose access", async () => {
    fetchMock.mockResolvedValue(ok({ loses_access: ["priya@example.com"], workspace_members: 12 }));
    const preview = await client.previewProjectVisibility("p1", { visibility: "private", keep_user_ids: [] });
    expect(lastCall()).toMatchObject({ url: "http://localhost:5200/v1/projects/p1/visibility/preview", method: "POST" });
    expect(preview.loses_access).toEqual(["priya@example.com"]);
  });

  it("appoints a Lead and URL-encodes the project id", async () => {
    fetchMock.mockResolvedValue(ok({ lead: "alex.morgan@example.com" }));
    await client.appointProjectLead("p 1", "alex.morgan@example.com");
    expect(lastCall()).toMatchObject({ url: "http://localhost:5200/v1/projects/p%201/lead", method: "POST", body: { user_id: "alex.morgan@example.com" } });
  });

  it("reads what deleting a project would remove", async () => {
    fetchMock.mockResolvedValue(ok({ impact: { conversations: 7, conversations_of_others: 2, folders: 3, members: 3, memory_entries: 4 }, artifacts: 3, documents: 2 }));
    const impact = await client.getProjectDeleteImpact("p1");
    expect(lastCall()).toMatchObject({ url: "http://localhost:5200/v1/projects/p1/delete-impact", method: "GET" });
    expect(impact.impact.conversations).toBe(7);
    expect(impact.documents).toBe(2);
  });

  it("moves a conversation, with confirmation and make-private flags", async () => {
    fetchMock.mockResolvedValue(ok({}, 204));
    await client.moveSessionToProject("s1", { project_id: "p2", folder_id: "f1", confirm_widening: true });
    expect(lastCall()).toMatchObject({
      url: "http://localhost:5200/v1/sessions/s1/project",
      method: "PUT",
      body: { project_id: "p2", folder_id: "f1", confirm_widening: true },
    });
    await client.moveSessionToProject("s1", { project_id: null, make_private: true });
    expect(lastCall().body).toEqual({ project_id: null, make_private: true });
  });

  it("rejects an unconfirmed widening move with the impact in the body", async () => {
    fetchMock.mockResolvedValue(ok({ code: "confirmation_required", impact: { widens_access: true, new_readers: null } }, 409));
    const err = await client.moveSessionToProject("s1", { project_id: "p2" }).catch((e) => e);
    expect(err).toBeInstanceOf(SovrantApiError);
    expect((err as SovrantApiError).status).toBe(409);
    expect(JSON.parse((err as SovrantApiError).body).impact.widens_access).toBe(true);
  });

  it("asks what a move would change, with and without a destination project", async () => {
    fetchMock.mockImplementation(async () => ok({ widens_access: false, new_readers: [] })); // a fresh Response per call
    await client.getSessionMoveImpact("s1", "p2");
    expect(lastCall().url).toBe("http://localhost:5200/v1/sessions/s1/move-impact?project_id=p2");
    await client.getSessionMoveImpact("s1");
    expect(lastCall().url).toBe("http://localhost:5200/v1/sessions/s1/move-impact");
  });
});
