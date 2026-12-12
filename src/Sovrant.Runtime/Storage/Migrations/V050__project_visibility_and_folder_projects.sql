-- V050: Team/Private projects and project-scoped conversation folders (roadmap Phase 149). Additive only.
--
-- projects.visibility is 'team' (every member of the workspace can open the project) or 'private'
-- (its explicit members, plus workspace admins). Before this migration a project with explicit members
-- already restricted access to them, so those projects migrate as 'private' and keep exactly the access
-- they had; a project with no explicit members was open to the whole workspace and migrates as 'team'.
-- No owner column: the person who creates a project is added to project_members as its Lead, and
-- existing projects have no Lead until a workspace admin appoints one.
ALTER TABLE projects ADD COLUMN visibility TEXT NOT NULL DEFAULT 'team';

UPDATE projects
   SET visibility = 'private'
 WHERE EXISTS (SELECT 1 FROM project_members m WHERE m.project_id = projects.project_id);

-- Folders now live inside a project. NULL means the built-in "No project" bucket, so every existing
-- folder keeps working as a top-level "No project" folder and nothing is rewritten. Like
-- sessions.project_id this is plain TEXT, not a foreign key: deleting a project is done by the
-- service, which moves its conversations to "No project" and removes its folders in one transaction.
ALTER TABLE session_folders ADD COLUMN project_id TEXT;
CREATE INDEX ix_session_folders_project ON session_folders(owner_user_id, project_id);

-- Sibling names stay unique ignoring case, now per project: two projects may each have a "Research"
-- folder. V048's index treats every top-level folder as one namespace, so it is replaced.
DROP INDEX ux_session_folders_sibling;
CREATE UNIQUE INDEX ux_session_folders_sibling_v2
    ON session_folders(owner_user_id, COALESCE(project_id, ''), COALESCE(parent_folder_id, ''), name COLLATE NOCASE);
