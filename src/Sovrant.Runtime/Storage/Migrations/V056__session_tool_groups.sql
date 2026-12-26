-- V056: a chat's tool group choices and loaded groups. Additive only.
--
-- NULL means every group is Auto and none is loaded.
ALTER TABLE sessions ADD COLUMN tool_groups TEXT;
