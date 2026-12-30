-- V060: built-in skill and tool text that named agents and tools that don't exist, or didn't say how to reach them.

UPDATE knowledge_pages
SET agents = '["coder","tdd-guide"]',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'tdd-workflow' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = '["Verify","Bash","Read","Grep","Glob"]',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'verification-loop' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = '["Read","Grep","Glob","Bash","LS"]',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'codebase-onboard' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = '["Agent","TeamStatus","Read"]',
    body = replace(replace(body, '5. **Monitor** — track progress via TaskList', '5. **Collect** — each Agent call returns that agent''s result when it finishes'), '4. **Dispatch** — launch agents in parallel using the Agent tool', '4. **Dispatch** — load the agent tools first (`LoadTools` with group `agents`), then launch agents in parallel using the Agent tool'),
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'team-builder' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET body = rtrim(body, char(10) || ' ') || '

## Tools to load first
Sleep and the Task tools come from `LoadTools` with group `extras`; Agent comes from group `agents`.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'autonomous-loop' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET body = rtrim(body, char(10) || ' ') || '

## Tools to load first
SkillCreate comes from `LoadTools` with group `extras`.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'skill-create' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET body = rtrim(body, char(10) || ' ') || '

## Reaching GitHub or an issue tracker
Use a connected integration, or the `gh` command with Bash where it is installed and signed in. If neither is available, say so and ask for the issues to be pasted. Never guess what they contain.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'project-flow' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'architecture-decision' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'article-writing' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'billing-ops' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'brand-voice' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'connections-optimizer' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'content-engine' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'crosspost' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'data-scraper' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'investor-materials' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'lead-intelligence' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'market-research' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## What can generate media
Sovrant has no image, video or audio generator of its own. Use a connected integration or a service the user has given access to. If there is none, deliver the finished prompt and say that nothing was generated.

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'media-gen' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'plan' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'product-lens' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'prompt-optimize' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'slides' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'ui-demo' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, '"Write"', '"Artifact","Write"'),
    body = rtrim(body, char(10) || ' ') || '

## Saving the result
Save files with the Artifact tool, or with Write when the user wants them in their folder and file tools are available. For Word, PowerPoint or PDF, call `LoadTools` with group `documents` and use DocumentGenerate.
',
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'video-explainer' AND tier = 'BuiltIn' AND kind = 'skills';

UPDATE knowledge_pages
SET tools = replace(tools, 'ArtifactTool', 'Artifact'),
    body = replace(body, 'ArtifactTool', 'Artifact'),
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'CodeCreate' AND tier = 'BuiltIn' AND kind = 'tools';

UPDATE knowledge_pages
SET tools = replace(tools, 'ArtifactTool', 'Artifact'),
    body = replace(body, 'ArtifactTool', 'Artifact'),
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'CodeCreateMulti' AND tier = 'BuiltIn' AND kind = 'tools';

UPDATE knowledge_pages
SET tools = replace(tools, 'ArtifactTool', 'Artifact'),
    body = replace(body, 'ArtifactTool', 'Artifact'),
    updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
WHERE slug = 'CodeValidate' AND tier = 'BuiltIn' AND kind = 'tools';
