-- V055: how many of a turn's input tokens the provider read from its cache. Additive only.
--
-- input_tokens still counts everything sent, so this is a part of it, not an addition.
ALTER TABLE token_usage ADD COLUMN cached_tokens INTEGER NOT NULL DEFAULT 0;
