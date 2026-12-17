# AgentDock

AgentDock is a small multi-tenant web app for creating Claude chat agents and embedding them in other websites. Each account brings its own Anthropic API key, so agents run on the key of the person who owns them.

## What you can do

- Write an agent's instructions and choose which Claude models it can use.
- Attach skill files to give an agent reusable guidance.
- Turn on web search with cited sources.
- Connect MCP servers and custom HTTP tools so an agent can take actions, with confirmation before sensitive ones.
- Preview the chat, then copy an embed snippet onto any site you have allowed.
- Run a signed-in chat from your own backend, with conversation history in your app or in AgentDock.

## Try it

A staging deployment is running at:

**https://agentdock-staging-fzeccvfrddemc5fj.eastus-01.azurewebsites.net/**

Sign-in uses Google. The app is still in testing on its Google OAuth credentials, so only approved accounts can sign in. To get access:

1. You need a Gmail address.
2. [Open an issue](https://github.com/max-szczurek/AgentDock/issues/new) titled "Access request" with the Gmail address you want approved. The owner will add it to the allowlist and reply on the issue.

Once you are approved, sign in with that Gmail account, add your Anthropic API key in Settings, and create your first agent.

This is an early test deployment, not a public launch. Expect rough edges, and expect data to change or be reset.

## How it fits together

- **AgentDock.Web**: ASP.NET Core Razor Pages on .NET 10. It serves the management UI, the widget API under `/api/widget/v1`, and the embeddable widget (`/embed/{agentId}` plus static files under `wwwroot/widget/v1`).
- **AgentDock.Core**: the Entity Framework Core model, the Claude runtime (streaming, tool loop, usage limits), skills, MCP and HTTP tools, and the SQL migrations.
- **AgentDock.Tests**: MSTest unit and integration tests.

Anthropic keys and connection credentials are encrypted before they are stored. A key held in Azure Key Vault wraps a per-secret data key, so the database never holds a usable secret on its own. Calls to MCP servers and HTTP tools go through a single outbound client that blocks private and self-referencing addresses.

## Azure resources

AgentDock is built to run on Azure. To host your own copy you need:

| Resource | What it is used for |
|---|---|
| App Service (Linux, .NET 10) | Runs `AgentDock.Web`. Turn on HTTPS only, Always On, and a system-assigned managed identity. Set the health check path to `/health`. To make App Service wait for readiness when replacing a worker, also set `WEBSITE_WARMUP_PATH=/health` and `WEBSITE_WARMUP_STATUSES=200`. |
| Azure SQL Database | Stores accounts, agents, conversations, usage, encrypted secrets, and the ASP.NET Core Data Protection key ring. Use SQL authentication with `Encrypt=True`. |
| Key Vault | Holds an RSA key that wraps stored secrets, and optionally a second RSA key that protects the Data Protection key ring. |
| Key Vault access for the app | Give the App Service managed identity `get`, `wrapKey`, and `unwrapKey` on those keys. This can be an access policy or the Key Vault Crypto User role. |
| Google OAuth client | Provides sign-in. Add `https://<your-host>/signin-google` as an authorized redirect URI. |

Database tables are created and updated by the app at startup from the embedded scripts in `AgentDock.Core/Migrations`. The scripts are additive and idempotent, and a SQL application lock keeps two instances from migrating at once.

On Azure the app authenticates to Key Vault with its managed identity, so no Azure credentials go in app settings. The Anthropic API key is not an app setting at all: each user enters their own in Settings.

## Configuration

Settings use flat names and can be supplied as environment variables, App Service application settings, or `dotnet user-secrets`. Nested settings use `:` in configuration files and `__` in environment variables.

| Setting | Required | Purpose |
|---|---|---|
| `AGENTDOCK_SQL_CONNECTION_STRING` | Yes | Connection string for the Azure SQL database. Outside Windows it must set `Trusted_Connection=False`, or the app refuses to start. |
| `AGENTDOCK_KEYVAULT_KEY_ID` | Yes | URL of the Key Vault key that wraps stored secrets, for example `https://<vault>.vault.azure.net/keys/<key-name>`. A versionless URL uses the current version. |
| `AGENTDOCK_GOOGLE_CLIENT_ID` | For sign-in | Google OAuth client ID. Without it and the secret below, the sign-in page reports that Google is not configured. |
| `AGENTDOCK_GOOGLE_CLIENT_SECRET` | For sign-in | Google OAuth client secret. |
| `AGENTDOCK_ALLOWED_EMAILS` | Outside Development | Comma-separated list of emails allowed to sign in. It is checked on every request, so removing an address locks that user out. If it is empty, everyone is denied except in the `Development` environment. |
| `AGENTDOCK_DATAPROTECTION_KEY_ID` | No | URL of a Key Vault key that protects the Data Protection key ring at rest. The key ring is stored in SQL either way, which keeps sign-in cookies valid across restarts and instances. |
| `AGENTDOCK_PUBLIC_BASE_URL` | Recommended | Public base URL of your deployment, used when building the embed snippet. |
| `ASPNETCORE_ENVIRONMENT` | No | `Development`, `Staging`, or `Production`. It controls the allowlist default, dev sign-in, and which credential is used for Key Vault. |
| `AGENTDOCK_DEV_LOGIN_SECRET` | No | Enables `/dev/login`, a shared-secret sign-in for testing. It must be at least 32 characters, and it only works in `Development` and `Staging`. In `Production` the page returns 404. |
| `AGENTDOCK_DEV_LOGIN_EMAILS` | With dev login | Comma-separated emails that dev sign-in may sign in as. |
| `AgentDock:DevLogin:Disabled` | No | Set to `true` to switch dev sign-in off without removing the secret. |
| `AgentDock:Outbound:AllowedPorts` | No | Ports that MCP and HTTP tools may call. Defaults to `443`. |
| `AgentDock:Outbound:AllowHttpForDevelopment` | No | Allow plain HTTP for outbound calls. It is honored only in `Development`. |
| `AgentDock:Outbound:SelfHosts` | No | Extra host names of this deployment that outbound calls must refuse. The App Service host name is added automatically. |
| `AZURE_CREDENTIALS_AGENTDOCK` | No | Development only. Service principal JSON with `tenantId`, `clientId`, and `clientSecret`, used to reach Key Vault. If it is absent, the app uses `DefaultAzureCredential`, for example your `az login`. |
| `AGENTDOCK_CLAUDE_API_KEY` | No | Used only by the live smoke tests. It is never used to answer for an agent. |

Keep real values out of the repository. Use `dotnet user-secrets` locally and application settings or Key Vault references in Azure.

## Run it locally

You need the .NET 10 SDK, a SQL Server or Azure SQL database you can write to, a Key Vault key, and a Google OAuth client with `https://localhost:7294/signin-google` as a redirect URI.

```bash
dotnet dev-certs https --trust
az login   # lets DefaultAzureCredential reach Key Vault

cd AgentDock.Web
dotnet user-secrets set AGENTDOCK_SQL_CONNECTION_STRING "<connection string>"
dotnet user-secrets set AGENTDOCK_KEYVAULT_KEY_ID "https://<vault>.vault.azure.net/keys/<key-name>"
dotnet user-secrets set AGENTDOCK_GOOGLE_CLIENT_ID "<client id>"
dotnet user-secrets set AGENTDOCK_GOOGLE_CLIENT_SECRET "<client secret>"

dotnet run --launch-profile https
```

The app listens on `https://localhost:7294` and `http://localhost:5294`. In `Development` an empty `AGENTDOCK_ALLOWED_EMAILS` lets any Google account in, so you do not need the allowlist locally. To skip Google while testing, set `AGENTDOCK_DEV_LOGIN_SECRET` (32 or more characters) and `AGENTDOCK_DEV_LOGIN_EMAILS`, then open `/dev/login`. A red banner shows whenever dev sign-in is on.

## Tests

```bash
dotnet test AgentDock.Tests
```

Unit tests need nothing. Integration tests that use SQL run only when `AGENTDOCK_SQL_CONNECTION_STRING` is set, and are skipped otherwise. They create throwaway `test-{guid}@agentdock.test` users and delete them afterward, but point them at a development database, not one with data you care about. The live Claude tests also need `AGENTDOCK_CLAUDE_API_KEY` and Key Vault access, and skip when those are missing.

## Deploying

Publish with `dotnet publish AgentDock.Web -c Release` and deploy the output to the App Service, for example with the `azure/webapps-deploy` GitHub Action. Set the configuration above as application settings first.

When a legacy hosted agent and Key Vault are configured on App Service, AgentDock loads that agent's model access during startup. The health endpoint returns 503 while that warm-up is in progress. It also reports the running build revision so deployment checks can distinguish the new worker from an earlier one.

## Embedding an agent

On an agent's Embed page, AgentDock shows a script tag to paste before the closing `</body>` of any page on an allowed origin. The snippet contains no secrets. Chat is served from a frame with a per-agent content security policy, so a site that is not on the agent's allowed-origin list cannot embed it.

### Hosted integrations

Use **Hosted integrations → New hosted integration** when your application's backend signs users in and renders chat. Create an MCP connection under **Connections** if the agent needs tools. Select one of your agents, choose a history owner, and optionally select the MCP connection and enter the exact tool names to allow. Hosted integrations expose only listed MCP tools that declare `annotations.readOnlyHint: true`.

**Use the connection’s authentication** uses the saved connection settings. **Host supplies a bearer token each turn** sends the host's `X-AgentDock-Mcp-Token` to the configured MCP endpoint as its bearer credential. This mode uses the connection's endpoint and timeout. If you set an MCP workspace argument, AgentDock removes it from the model-facing schema and fills it from `X-AgentDock-Workspace`. Your MCP server should validate the delegated credential and enforce its user, workspace, and tool permissions.

Create a server key on the integration page and copy it to your backend’s secret store. AgentDock shows each new key once. A key authenticates only its integration. To rotate a key, create a second one, update your backend, then revoke the first. Revocation and disabling an integration take effect on subsequent requests.

The host authenticates the user and verifies workspace access before calling AgentDock. It sends `Authorization: Bearer <integration key>`, `X-AgentDock-User`, and `X-AgentDock-Workspace`. The two scope headers use nonempty UUIDs. Keep the key and any delegated MCP token on the backend. The browser calls your application.

#### Host application stores history

Call `POST /api/hosted-integrations/v1/{integrationId}/turns`. Send the messages to include in the model’s context, oldest first, ending with the current user message. Each entry has a `role` of `user` or `assistant` and a `text` value. The request accepts up to 40 entries and 32,000 text characters in total. The agent's configured message limit also applies to the current user message.

```bash
curl --no-buffer "$AGENTDOCK_URL/api/hosted-integrations/v1/$INTEGRATION_UUID/turns" \
  -H "Authorization: Bearer $AGENTDOCK_INTEGRATION_KEY" \
  -H "X-AgentDock-User: $HOST_USER_UUID" \
  -H "X-AgentDock-Workspace: $HOST_WORKSPACE_UUID" \
  -H "X-AgentDock-Mcp-Token: $HOST_MCP_TOKEN" \
  -H 'Content-Type: application/json' \
  --data '{"messages":[{"role":"user","text":"Which parts are in the back room?"}]}'
```

Use the MCP token header for the per-turn credential option. AgentDock retains aggregate usage in this history mode. Your host stores the conversation and provides the relevant messages on the next turn.

#### AgentDock stores history

Under `/api/hosted-integrations/v1/{integrationId}/conversations`, use `POST` to start a conversation and `GET` to list conversations with messages. Use `GET /{conversationId}` to reopen it. Send `{"text":"..."}` to `POST /{conversationId}/turns` for a streamed reply. AgentDock scopes the conversation to the integration, user, and workspace. Create a new integration to choose a different agent or history owner.

#### Share page context

Enable **Accept page context** in the hosted integration editor. Both hosted turn endpoints accept an optional
`pageContext` object alongside the existing request fields.

```json
{
  "version": 1,
  "page": { "id": "purchase-order", "title": "Purchase order" },
  "entity": { "type": "PurchaseOrder", "id": "c922eb28-c6db-49eb-8be8-1989dcfa5a40", "label": "PO-1042" },
  "data": { "outstandingQuantity": 60 }
}
```

Supply `version` and `page` with `id` and `title`. You can also include an entity, a selection of up to
20 entity references, object-valued `filters` and `data`, and an ISO 8601 `capturedAt` timestamp. Keep the
snapshot under 8 KiB of UTF-8 JSON. A disabled integration or invalid snapshot returns HTTP 400 when a
snapshot is supplied.

Capture approved application fields when the user sends a message. In a JavaScript host, use the same
application state that renders the selected record.

```javascript
const pageContext = currentOrder
    ? {
        version: 1,
        page: { id: "purchase-order", title: "Purchase order" },
        entity: { type: "PurchaseOrder", id: currentOrder.id, label: currentOrder.number }
      }
    : undefined;

await fetch("/api/assistant/turn", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ text: draft, pageContext })
});
```

Your backend forwards the snapshot after checking the user's access. A snapshot enables only read-only
MCP tools for that turn, and the MCP server still checks user and workspace permissions. AgentDock
uses the snapshot for the current reply and does not store its payload with the conversation.
Assistant replies can refer to fields from the snapshot. Provide a preview and an option to omit
context when users send a message.

#### Read the reply stream

Check the HTTP status, then read `text/event-stream`. Ignore lines starting with `:`, which keep the connection active during waits. Each `data:` line contains a JSON event.

| `type` | Client behavior |
| --- | --- |
| `status` | Display the progress message from `text`. |
| `delta` | Append `text` to the reply. |
| `done` | Finalize the reply. |
| `error` | Treat the reply as incomplete and show the error from `text`. |

Closing the request cancels the turn. A connection that ends before `done` or `error` is an interrupted turn.

### Chat attachments

In the agent editor, enable **Chat attachments** and choose extensions, size limits, files per message, and retention. PDF, Markdown, plain text, CSV, DOCX, XLSX, JPEG, PNG, WebP, and GIF are supported. PDF pages and images use Claude document and image blocks. Word and Excel are parsed as structured text and tables. Excel formulas use cached cell values.

Widget and AgentDock-managed hosted conversations use the private Blob container at `AgentDock__Attachments__ContainerUri`. Create the container before enabling uploads and grant the app identity only blob read, create, delete, and tag-read access to it. Enable Defender for Storage on-upload malware scanning and scan-result index tags. Uploads become readable only when the app observes a clean scan. Use a container lifecycle rule to remove orphaned blobs and handle any storage-level version or soft-delete retention. AgentDock expires draft uploads after 24 hours and purges expired or removed files in its background worker.

Hosts that own conversation history can obtain limits from `GET /api/hosted-integrations/v1/{integrationId}/attachment-policy`. Authenticate it with the same integration key and user and workspace headers as the turn API. Keep originals in host-owned storage and call `POST /api/hosted-integrations/v1/{integrationId}/attachment-turns` with:

- A multipart field named `request` containing JSON with `turn` and optional `policy` properties. The turn has the same fields as the text-turn API. The optional policy can narrow `allowedTypes`, `maxFileMiB`, `maxTotalMiB`, `maxFiles`, or set `enabled` to false.
- One file part per authorized, scanned file. Use its UUID as the field name and its display name as the filename.

The attachment route has the same streamed response as the text route. Attachment turns enforce read-only business tools. A host can also send `readOnly: true` on a text turn when its conversation still contains information derived from attachments. File references use `[[source:attachment-uuid:location]]`. Render these as controls that call an authorization-checked host download route and show the cited location. For PDFs, open the file at the cited page.

### Legacy hosted endpoints

Existing integrations using `AgentDock__HostedChat__AgentId`, `AgentDock__HostedChat__HostKey`, and `AgentDock__HostedChat__McpUrl` can continue to call `/api/hosted-execution/v1/turns` and `/api/hosted-chat/v1/conversations` during cutover. Their server sends the legacy bearer secret, the same user and workspace headers, and a short-lived MCP token for each turn.

For legacy stored chats, set `AgentDock__HostedChat__HistoryMode=ReadOnly` after moving new turns to a configurable integration. Use `GET /api/hosted-chat/v1/conversations/export?offset=0` to page through metadata for the authenticated legacy user and workspace. Follow `nextOffset` until it is `null`, fetching each conversation's messages by ID. Use `Disabled` to retire the legacy conversation routes after migration. Existing transcripts remain subject to the owner’s retention policy.

## Widget display modes

The **Embed** page offers two snippets. The default docked launcher toggles a chat panel in the configured corner. Add `data-mode="fullscreen"` to the loader script on a dedicated chat page to fill the viewport immediately. Both layouts render Markdown and keep the composer visible as the thread scrolls. Enter sends and Shift+Enter inserts a line break. The composer scrolls internally after eight lines or sooner on short screens.

### Hosted integration tool access

List read-only MCP tools by name in the integration’s allowed tools. Use `write:tool_name` to let hosted chat execute a tool that can change data. The integration treats each entry as approval to run that tool and uses its configured MCP credential. If a workspace argument is configured, AgentDock binds it on every call. The MCP server must enforce its own authorization.
