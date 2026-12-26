-- V057: the Library (Phase 169) - documents and pages a team gives its agents to read. Additive only.
--
-- Only the text is kept, not the uploaded file.
CREATE TABLE library_items (
    item_id       TEXT PRIMARY KEY,
    workspace_id  TEXT NOT NULL,
    project_id    TEXT,
    owner_user_id TEXT NOT NULL,
    scope         TEXT NOT NULL,   -- 'me' | 'project' | 'team'
    kind          TEXT NOT NULL,   -- 'document' | 'page'
    name          TEXT NOT NULL,
    file_name     TEXT,
    use_mode      TEXT NOT NULL DEFAULT 'relevant',  -- 'relevant' | 'always' | 'off'
    source        TEXT NOT NULL,   -- 'upload' | 'page' | 'artifact'
    body          TEXT NOT NULL DEFAULT '',
    page_count    INTEGER,
    added_at      TEXT NOT NULL,
    updated_at    TEXT NOT NULL
);
CREATE INDEX idx_library_items_workspace ON library_items(workspace_id, scope);

CREATE TABLE library_chunks (
    chunk_id INTEGER PRIMARY KEY,
    item_id  TEXT NOT NULL,
    seq      INTEGER NOT NULL,
    location TEXT NOT NULL DEFAULT '',
    text     TEXT NOT NULL
);
CREATE INDEX idx_library_chunks_item ON library_chunks(item_id, seq);

CREATE VIRTUAL TABLE library_chunks_fts USING fts5(
    text, content='library_chunks', content_rowid='chunk_id', tokenize='porter unicode61');

CREATE TRIGGER library_chunks_ai AFTER INSERT ON library_chunks BEGIN
    INSERT INTO library_chunks_fts(rowid, text) VALUES (new.chunk_id, new.text);
END;
CREATE TRIGGER library_chunks_ad AFTER DELETE ON library_chunks BEGIN
    INSERT INTO library_chunks_fts(library_chunks_fts, rowid, text) VALUES ('delete', old.chunk_id, old.text);
END;
CREATE TRIGGER library_items_ad AFTER DELETE ON library_items BEGIN
    DELETE FROM library_chunks WHERE item_id = old.item_id;
END;
