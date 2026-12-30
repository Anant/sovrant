-- V059: the team's own skills (Phase 169): who can use each one, its files, and which chats added it.
CREATE TABLE team_skills (
    skill_id           TEXT PRIMARY KEY,
    workspace_id       TEXT NOT NULL,
    project_id         TEXT,
    owner_user_id      TEXT NOT NULL,
    scope              TEXT NOT NULL,   -- 'me' | 'project' | 'team'
    name               TEXT NOT NULL,
    description        TEXT NOT NULL DEFAULT '',
    command            TEXT NOT NULL,
    instructions       TEXT NOT NULL,
    use_when           TEXT NOT NULL DEFAULT 'added',  -- 'added' | 'fits'
    source             TEXT NOT NULL,   -- 'written' | 'pasted' | 'upload' | 'git'
    source_url         TEXT,
    source_path        TEXT,
    source_commit      TEXT,
    update_commit      TEXT,
    scripts_allowed_by TEXT,            -- NULL: scripts are off
    added_by_name      TEXT NOT NULL DEFAULT '',
    added_at           TEXT NOT NULL,
    updated_at         TEXT NOT NULL
);
CREATE INDEX idx_team_skills_workspace ON team_skills(workspace_id, scope);

CREATE TABLE team_skill_files (
    skill_id  TEXT NOT NULL,
    path      TEXT NOT NULL,
    content   BLOB NOT NULL,
    is_script INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (skill_id, path)
);
CREATE TRIGGER team_skills_ad AFTER DELETE ON team_skills BEGIN
    DELETE FROM team_skill_files WHERE skill_id = old.skill_id;
END;

CREATE TABLE session_skills (
    session_id TEXT NOT NULL,
    skill      TEXT NOT NULL,   -- a team skill's id, or 'builtin:' and a built-in's name
    PRIMARY KEY (session_id, skill)
);

CREATE TABLE skill_settings (
    workspace_id    TEXT PRIMARY KEY,
    git_admins_only INTEGER NOT NULL DEFAULT 0
);

-- Skills a team already wrote become team skills in every workspace, personal ones included.
INSERT INTO team_skills
    (skill_id, workspace_id, project_id, owner_user_id, scope, name, description, command, instructions, use_when, source, added_at, updated_at)
SELECT lower(hex(randomblob(16))), w.workspace_id, NULL, w.owner_id, 'team', k.slug, k.description,
       CASE WHEN k.trigger IS NULL OR k.trigger = '' THEN '/' || k.slug ELSE k.trigger END,
       k.body, 'added', 'written',
       strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
FROM (SELECT slug, description, trigger, body, MAX(updated_at) FROM knowledge_pages
      WHERE kind = 'skills' AND tier <> 'BuiltIn' GROUP BY lower(slug)) k
CROSS JOIN (SELECT workspace_id, MIN(owner_id) AS owner_id FROM (
                SELECT workspace_id, owner_id FROM workspaces
                UNION ALL SELECT 'ws-personal-' || user_id, user_id FROM users)
            GROUP BY workspace_id) w;

-- Only once a copy exists: with nobody set up yet, the rows stay where they are.
DELETE FROM knowledge_pages
WHERE kind = 'skills' AND tier <> 'BuiltIn' AND EXISTS (SELECT 1 FROM team_skills);
