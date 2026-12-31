-- V053: the engine a conversation runs on (roadmap Phase 164). Additive only.
--
-- NULL means Sovrant's own engine, which every conversation from before this used.
ALTER TABLE sessions ADD COLUMN engine TEXT;
