-- V052: approvals a person asked Sovrant to remember (roadmap Phase 161). Additive only.
--
-- kind is 'folder' (a folder on disk) or 'command'; value is the folder's path or the command.
-- session_id is the conversation it belongs to; NULL means every conversation of this person, which only
-- makes sense with expires_at. Plain TEXT, not a foreign key: conversations can live on Postgres.
CREATE TABLE remembered_approvals (
    approval_id TEXT PRIMARY KEY,
    user_id     TEXT NOT NULL,
    session_id  TEXT,
    kind        TEXT NOT NULL,
    value       TEXT NOT NULL,
    created_at  TEXT NOT NULL,
    expires_at  TEXT
);
CREATE UNIQUE INDEX ux_remembered_approvals
    ON remembered_approvals(user_id, COALESCE(session_id, ''), kind, value);
