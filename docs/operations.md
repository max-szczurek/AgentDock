# Running AgentDock

[AgentDock](../README.md) · [Hosted API](hosted-integrations.md)

## Run it locally

You need the .NET 10 SDK, a SQL Server or Azure SQL database you can write to, a Key Vault key, and either the development login described below or a Google OAuth client with `https://localhost:7294/signin-google` as a redirect URI.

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

Once signed in, add an Anthropic API key under **Settings**, create an agent, choose a model, and send a message in **Preview**. Verify the reply before adding tools. The preview uses the owner's Anthropic account.

## Roll out draft and publish

Migration `0016_agent_drafts` adds private draft storage and keeps existing agent IDs and enablement. Existing embeds and hosted integrations continue to read the published agent record.

Rehearse the migration on a copy of the database and check an existing embed and a hosted integration. Before releasing to a shared database, drain old console instances so no earlier version can save agent changes directly. Verify that a draft opens in preview and that a public client keeps using the published configuration until publication.

For rollback, pause console writes and keep the additive schema. Retain draft data and serve the last published configuration. Do not reopen console writes on a build that predates draft isolation.

## Tests

```bash
dotnet test AgentDock.Tests
```

Unit tests run without external services. Integration tests that use SQL run only when `AGENTDOCK_SQL_CONNECTION_STRING` is set, and are skipped otherwise. They create throwaway `test-{guid}@agentdock.test` users and delete them afterward, but point them at a development database, not one with data you care about. The live Claude tests also need `AGENTDOCK_CLAUDE_API_KEY` and Key Vault access, and skip when those are missing.

## Azure resources

The staging deployment uses the following services. Blob Storage is optional for text-only deployments.

| Resource | What it is used for |
|---|---|
| App Service (Linux, .NET 10) | Runs `AgentDock.Web`. Turn on HTTPS only, Always On, and a system-assigned managed identity. Set the health check path to `/health`. To make App Service wait for readiness when replacing a worker, also set `WEBSITE_WARMUP_PATH=/health` and `WEBSITE_WARMUP_STATUSES=200`. |
| Azure SQL Database | Stores accounts, agents, conversations, usage, encrypted secrets, and the ASP.NET Core Data Protection key ring. Use SQL authentication with `Encrypt=True`. |
| Key Vault | Holds an RSA key that wraps stored secrets, and optionally a second RSA key that protects the Data Protection key ring. |
| Key Vault access for the app | Give the App Service managed identity `get`, `wrapKey`, and `unwrapKey` on those keys. This can be an access policy or the Key Vault Crypto User role. |
| Google OAuth client | Provides sign-in. Add `https://<your-host>/signin-google` as an authorized redirect URI. |

Database tables are created and updated by the app at startup from the embedded scripts in `AgentDock.Core/Migrations`. The scripts are additive and idempotent, and a SQL application lock keeps two instances from migrating at once.

On Azure the app authenticates to Key Vault with its managed identity, so no Azure credentials go in app settings. Each owner supplies their Anthropic key in Settings.

## Configuration

Settings use flat names and can be supplied as environment variables, App Service application settings, or `dotnet user-secrets`. Nested settings use `:` in configuration files and `__` in environment variables.

| Setting | Required | Purpose |
|---|---|---|
| `AGENTDOCK_SQL_CONNECTION_STRING` | Yes | Connection string for the Azure SQL database. Outside Windows it must disable integrated security, for example with `Trusted_Connection=False`, or the app refuses to start. |
| `AGENTDOCK_KEYVAULT_KEY_ID` | For stored secrets | URL of the Key Vault key that wraps stored secrets, for example `https://<vault>.vault.azure.net/keys/<key-name>`. A versionless URL uses the current version. |
| `AGENTDOCK_GOOGLE_CLIENT_ID` | For sign-in | Google OAuth client ID. Without it and the secret below, the sign-in page reports that Google is not configured. |
| `AGENTDOCK_GOOGLE_CLIENT_SECRET` | For sign-in | Google OAuth client secret. |
| `AGENTDOCK_SENDGRID_API_KEY` | For account email | SendGrid key restricted to Mail Send. Store it as a secret. |
| `AGENTDOCK_SENDGRID_FROM_NAME` | For account email | Sender display name, such as AgentDock. |
| `AGENTDOCK_SENDGRID_FROM_EMAIL` | For account email | Verified sender address. Authenticate the sender domain before production use. |
| `AGENTDOCK_EMAIL_ENROLLMENT_ENABLED` | Optional | Set to `false` to pause password signup, adding passwords and linking new Google identities to existing password accounts. Existing sign-in, Google mailbox verification and password recovery continue. |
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

## Managed attachments

Widget and AgentDock-managed hosted conversations use the private Blob container at `AgentDock__Attachments__ContainerUri`. Create the container before enabling uploads and grant the app identity only blob read, create, delete, and tag-read access to it. Enable Defender for Storage on-upload malware scanning and scan-result index tags. Uploads become readable only when the app observes a clean scan. Use a container lifecycle rule to remove orphaned blobs and handle any storage-level version or soft-delete retention. AgentDock expires draft uploads after 24 hours and purges expired or removed files in its background worker.

For host-owned history, configure storage and scanning in the host and use the [multipart turn endpoint](hosted-integrations.md#host-managed-files).

## Deployment and readiness

### Validate sign-in before rollout

Set a trusted HTTPS `AGENTDOCK_PUBLIC_BASE_URL` and a verified SendGrid sender. Use controlled addresses on the private beta allowlist to test password-first linking, Google-first enrollment, third-party email verification, recovery and sign-out. Test expired and used links. Confirm that each pair of sign-in methods opens the same workspace.

Migration 0017 stops if existing rows share a normalized email. Review those identities and their workspace ownership before retrying. Pause enrollment if sign-in checks fail. Keep a compatible build with the secured Google callback available for rollback.

The bundled password screening list uses entries of at least 15 characters from the [NCSC common password dataset](https://github.com/danielmiessler/SecLists/blob/master/Passwords/Common-Credentials/100k-most-used-passwords-NCSC.txt). It is checked locally. The list covers common passwords from the dataset.

The [staging workflow](../.github/workflows/main_agentdock-staging.yml) runs on pushes to `main` that touch the Web, Core, or Tests projects or the workflow itself. It also supports manual dispatch. The deploy job targets `main`. It runs after packaging and verifies that `/health` reports the expected Git revision. Documentation-only changes do not trigger deployment.

Publish with `dotnet publish AgentDock.Web -c Release` and deploy the output to the App Service, for example with the `azure/webapps-deploy` GitHub Action. Set the configuration above as application settings first.

When a legacy hosted agent and Key Vault are configured on App Service, AgentDock loads that agent's model access during startup. The health endpoint returns 503 while that warm-up is in progress. It also reports the running build revision so deployment checks can distinguish the new worker from an earlier one.

A healthy response confirms SQL connectivity and reports the build revision. Check **Preview** separately to verify model access. For a hosted integration, also run a scoped read against a known record and reopen the conversation through its history owner.
