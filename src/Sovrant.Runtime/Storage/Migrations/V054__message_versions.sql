-- V054: message versions (regenerate, edit and resend; roadmap Phase 152). Additive only.
--
-- Both stay NULL until a conversation gets its first second version: it is then read in entry_id order, as before.
-- After that each entry names the one it follows ('' for the first), and the session names the last one on screen.
ALTER TABLE session_entries ADD COLUMN parent_uid TEXT;
ALTER TABLE sessions ADD COLUMN head_uid TEXT;
