-- The session columns added since session kind and run status. Same as db/postgres/PostgresSchema.sql.

-- Phase 164 (V053 in SQLite): the engine a conversation runs on. NULL means Sovrant's own.
ALTER TABLE sessions ADD COLUMN IF NOT EXISTS engine TEXT;

-- V056: tool group choices and loaded groups per conversation.
ALTER TABLE sessions ADD COLUMN IF NOT EXISTS tool_groups TEXT;

-- Phase 152 (V054 in SQLite): message versions. NULL in a conversation that has none.
ALTER TABLE session_entries ADD COLUMN IF NOT EXISTS parent_uid TEXT;
ALTER TABLE sessions ADD COLUMN IF NOT EXISTS head_uid TEXT;
