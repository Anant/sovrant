-- V058: Sovrant's own material can no longer be changed (Phase 169). What a team had written over it, or added to the
-- built-in code and document templates, is kept: skills stay skills under a new name, the rest becomes Library pages.

-- A team skill that took a built-in's name or command moves aside, so the built-in works as shipped again.
UPDATE OR IGNORE knowledge_pages
SET slug = slug || '-yours',
    name = name || '-yours',
    trigger = CASE WHEN trigger IS NULL OR trigger = '' THEN trigger ELSE trigger || '-yours' END
WHERE kind = 'skills' AND tier <> 'BuiltIn'
  AND EXISTS (SELECT 1 FROM knowledge_pages b
              WHERE b.kind = 'skills' AND b.tier = 'BuiltIn'
                AND (lower(b.slug) = lower(knowledge_pages.slug)
                     OR lower(b.name) = lower(knowledge_pages.name)
                     OR (knowledge_pages.trigger <> '' AND lower(b.trigger) = lower(knowledge_pages.trigger))));

-- Edited or added code and document templates become team pages in every workspace's Library.
INSERT INTO library_items
    (item_id, workspace_id, project_id, owner_user_id, scope, kind, name, file_name, use_mode, source, body, page_count, added_at, updated_at)
SELECT lower(hex(randomblob(16))), w.workspace_id, NULL, w.owner_id, 'team', 'page',
       k.name || CASE k.kind WHEN 'guidelines' THEN ' (your code template)' ELSE ' (your document template)' END,
       NULL, 'relevant', 'page', k.body, NULL,
       strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
FROM knowledge_pages k CROSS JOIN workspaces w
WHERE k.kind IN ('guidelines', 'document-templates') AND k.tier <> 'BuiltIn';

INSERT INTO library_chunks (item_id, seq, location, text)
SELECT i.item_id, 0, '', i.body
FROM library_items i
WHERE NOT EXISTS (SELECT 1 FROM library_chunks c WHERE c.item_id = i.item_id)
  AND (i.name LIKE '% (your code template)' OR i.name LIKE '% (your document template)')
  AND i.body <> '';

-- Only once a copy exists: with no workspace yet, the rows stay where they are.
DELETE FROM knowledge_pages
WHERE kind IN ('guidelines', 'document-templates') AND tier <> 'BuiltIn'
  AND EXISTS (SELECT 1 FROM workspaces);
