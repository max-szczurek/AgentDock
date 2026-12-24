# Blabbo management API

Create a personal key in **Settings → Personal API keys**. Give each application its own expiring key. Grant access only to trusted servers. Keys cover the entire management API, including future writes. Stored provider secrets, login methods and personal key administration remain outside this API. For key rotation and emergency revocation, see the [user manual](user-manual.md#manage-personal-api-keys).

## First request

Inject BLABBO_MANAGEMENT_KEY from a secret manager into the process environment. This example uses Python's standard library. It prints only agent names. Do not log headers or key creation responses.

```python
import json
import os
from urllib.request import Request, urlopen

request = Request("https://blabbo.dev/api/v1/agents?page=1&size=50",
                  headers={"Authorization": "Bearer " + os.environ["BLABBO_MANAGEMENT_KEY"]})
with urlopen(request, timeout=15) as response:
    page = json.load(response)
    print(page["total"], [agent["name"] for agent in page["items"]])
```

The [OpenAPI document](management.openapi.json) covers the current endpoints. All require HTTPS. The server checks key validity on every call. A successful check updates last use, including **Test key**. Invalid, expired, suspended and revoked access returns 401. Foreign and missing agents both return 404. The current single-instance limit is 120 requests per IP per minute. On 429, wait a minute before retrying. Keep X-Request-Id for troubleshooting.

| GET path under /api/v1 | Result |
| --- | --- |
| /auth/check | 204 with no body |
| /agents | Root agent names, IDs, published and enabled flags. Page starts at 1, size defaults to 50 and is capped at 100. |
| /agents/{id} | Draft and published snapshots, either of which may be null. Effective means the editor version, preferring the draft. Visitors use the published version when enabled. |
| /agents/{id}/changes | Field names that differ in the selected view below. A first draft returns unpublished. |

The initial view covers name, default model, model lock, model selector, required knowledge, appearance and allowed origins. Changes outside this view, including instructions, limits, knowledge assignments and tool bindings, are omitted. An empty array does not establish that all settings match. The editor remains the complete publishing review. Use a root ID for every lookup. Detail and changes responses include an ETag derived from the saved versions.

## Operation inventory

Only the GET operations above are public management routes today. The rest of this table maps the existing UI to proposed interfaces. MCP and signed-in Help access are planned. Review means explicit approval before any write. UI only means no external management operation. The server resolves the actor and account on each request.

| Screen | Handler or client action | Core method or service | Validation | Affects | REST under /api/v1 | MCP proposal | Help | Regression coverage or next test |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Agents | Get, View | AgentService.ListAsync, account preference | owner | roots, view | GET /agents, view UI only | list_agents | read | ManagementTests |
| Agents | Duplicate, Toggle, Delete | AgentService.DuplicateAsync, SetEnabledAsync, DeleteAsync | owner, published state | root, sessions | POST /agents/{id}/duplicate, enable, disable, DELETE /agents/{id} | duplicate_agent, set_enabled, delete_agent | review | AgentPagesTests |
| Editor | Get, compare | ManagementAgents.GetAsync | owner, root ID | draft, published | GET /agents/{id}, /changes | get_agent, compare_agent_versions | read | ManagementTests |
| Editor | Post, Save draft | AgentDraftService.CreateAsync, ManagementAgents.SaveAsync | AgentService.Validate, row version | draft, origins, audit | POST /agents, PATCH /agents/{id}/draft | create_agent, update_draft | review | ManagementDraftTests |
| Editor | SaveSkills, SaveKnowledge, Tools.Post | SaveAssignmentsAsync, KnowledgeAssignments, AgentToolService | ownership, order, grants, revision | draft bindings | PUT /agents/{id}/bindings | update_bindings | review | AgentPagesTests, cross-owner binding |
| Editor | Publish, Discard | AgentDraftService.PublishAsync, DiscardAsync | revision, available dependencies | live state, visitor sessions | POST /agents/{id}/publish, discard | publish_agent, discard_draft | review | ManagementDraftTests |
| Editor | TestSearch, Preview.Get, Session | IWebSearchProbe, IVisitorSessionService | owner, provider, quota | private session, costs | POST /agents/{id}/preview, test-search | preview_agent, test_search | review | private preview isolation |
| Embed, transcripts | Get, copy | AgentService.GetAsync, owned conversation query | owner, visibility | snippet, messages | GET /agents/{id}/embed, transcripts | get_embed, list_transcripts | read if allowed | foreign transcript |
| Knowledge | Get, Create, CreateDocumentLibrary, Delete | KnowledgeLibraries | pilot, ownership | library and index | GET, POST, DELETE /libraries | manage_libraries | read or review | library isolation |
| Knowledge | AddWebsite, UploadDocument, ImportDocument, SavePastedText, DeleteDocument | KnowledgeLibraries, KnowledgePublicSources | scope, file scan, size, ownership | source, storage | POST, DELETE /libraries/{id}/sources | manage_sources | review | replacement and deletion |
| Knowledge | Visibility, Assignment, Sync, Refresh, Search | KnowledgeAssignments, KnowledgeLibraries | revision, ready state, quota | grants, retrieval, jobs | POST /libraries/{id}/actions | review_sources, refresh_source, search_library | review | unapproved source denial |
| Skills | Get, Upload, Post, Preview, Delete | ISkillService | owner, prompt limits | skill files | GET, POST, PATCH, DELETE /skills | manage_skills | read or review | skill assignment isolation |
| Connections | Get, Template, Post, Test, Discover, Delete | IConnectionService | endpoint policy, secret protection | credentials, discovery cache | /connections and test, discover | manage_connections | read or review | ConnectionPagesTests |
| HTTP tools | Get, Post, Advanced, Test, Delete | IHttpToolService | connection owner, request policy | tool, outbound calls | /http-tools and test | manage_http_tools | read or review | HttpToolTests |
| Hosted integrations | Get, Post, CreateKey, RevokeKey | HostedIntegrationService | agent owner, history mode | integration, hosted credentials | /hosted-integrations and keys | manage_hosted | review, secret handoff | HostedIntegrationTests |
| Settings | Get, Save, Remove, Refresh | IAnthropicCredentialService | provider check, write-only secret | model catalog, account | /provider and refresh | manage_provider | trusted handoff | CredentialServiceTests |
| Personal API keys | Get, Create, Revoke, show, copy, test | ManagementKeys | fresh login for issue, anti-forgery, owner | personal credentials | UI only except GET /auth/check | none | link only | ManagementTests |
| Account, development login | Login, Email, Complete, Security, Logout, Google callback and linking | Identity, AccountCredentials | sign-in, verified email | identity | UI only | none | link only | AccountSignInTests |
| Shell, public pages | menu, Help links, editor tabs, dirty checks, password toggles, copy, progress polling | console.js, help-navigation.js | route availability | browser display | UI only | none | navigate | test-help-navigation.py |
