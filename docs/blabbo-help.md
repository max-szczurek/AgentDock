# Operate Blabbo Help

Blabbo Help is the documentation and settings assistant for blabbo.dev. Its source is [the Blabbo user manual](user-manual.md). The signed-out copy at [blabbo.dev/help/user-manual.md](https://blabbo.dev/help/user-manual.md) is built from that same file.

## Signed-in My agents mode

The documentation prompt below applies only to manual chat. My agents uses AccountHelp and the authenticated site session. This path requires the configured public Help agent, its bound Help reference, same-origin browser context and the active owner cookie. The selected ID is scoped to that owner. The site pays for Haiku and the normal Help turn limits apply. Haiku can request a draft review with propose_draft. The server validates the requested fields, computes the diff and keeps one pending proposal for ten minutes. The decision endpoint requires the same Help session and owner, consumes the proposal once and rechecks the draft and published versions before saving. Check help.draft.approved in ManagementEvent for successful saves. There is no personal key, external tool loop or visitor transcript. Only the last four completed exchanges for one agent are retained in the temporary Help session.

Verify My agents on a signed-in page. Ask about model choice and compare with Open editor. Switch back to docs and confirm the private exchange disappears. Verify no picker in signed-out Help or a regular widget. Run AccountHelpTests via the PrivateHelp test name and the Help navigation browser check.

## Configure the agent

In the Blabbo owner workspace, use a dedicated **Blabbo User Manual** library. Upload the Markdown from the deployed revision and wait for **Ready**. Record the revision and SHA-256 of the uploaded file in the release verification. Keep additional knowledge private and outside this library.

Create **Blabbo Help** and configure its draft as follows.

| Control | Value |
| --- | --- |
| Default model family | Haiku |
| Use only the default model family | On, with the optional model pin empty |
| Let visitors choose a model | Off |
| Knowledge | Blabbo User Manual only |
| Require an assigned source for answers | On |
| Tools, connections, skills and hosted integrations | None |
| Web search, chat attachments and developer session IDs | Off |
| Allowed origins | `https://blabbo.dev` |
| Title, icon and position | Blabbo Help, Help, bottom right |
| Visitor, IP and daily turn limits | 8 per visitor per hour, 12 per IP per hour, 40 per day |

Use this system prompt.

> You are Blabbo Help. Walk users through Blabbo configuration using only the Blabbo user manual. Give concise steps with exact screen and button names. Explain checks and save, publish, or enable steps when needed. Ask for clarification when needed. Say when the manual does not provide an answer. You cannot see or change any account or settings. For requests to make a change, explain the steps without claiming to have acted. Never ask for credentials or reveal secrets.

Use a short welcome message that tells visitors what they can ask and reminds them to leave out passwords and keys. Set per-visitor, IP and daily limits appropriate for sharing the deployment's knowledge capacity with other agents. Open **Preview** and make sure the manual can answer a known question. Turn on **Allow selection for visitors** for the manual, save its **Allow visitors to use** approval on the agent, and publish the draft. Keep the shared-layout embed off until the published verification succeeds.

## Manual revision

The Phase 4 refresh published the manual from `71631b8b1ccc126bb3a710e99e15f6080fd32998` in the dedicated **Blabbo User Manual · 71631b8** library. The verified file SHA-256 is `1754127e69140454045d46ac46fa1b074d1742ad207a0cc11525f7364ad9ba8f`. The launch library was detached and retained for rollback. When checking a refresh, ask about hosted key rotation, then ask which status the revoked key returns (401) and whether personal keys remain active (yes).

The launch upload uses the manual from `29f82e0730ea55bb44456a62122e4a85e358f8a3`. Its SHA-256 is `4fd2dac1e9b75383434c800a88b8dc99271d8a2cf8fe8f272e9b890ddab78003`.

## Deploy the site launcher

The app settings `Blabbo__Help__AgentId` and `Blabbo__Help__Enabled` control the shared-layout embed. Configure the ID of the published public agent and set the switch to `true` to show it. Reopen Help after navigating in the same tab to read the conversation. Only an opaque reference goes in session storage. A server record binds it to the site session and current identity until 30 minutes of Help inactivity. New chat, signing in or out, switching accounts, restarting the server or changing instances can start a fresh conversation. Blocking storage limits continuity to the current page. The app may retain stored transcripts according to the [privacy policy](https://blabbo.dev/privacy).

Verify the live revision in [health](https://blabbo.dev/health). Open signed-out and signed-in pages, including a narrow mobile viewport, and check the bottom-right launcher. Ask a supported question and look for a manual citation. Verify Haiku is used and there is no model picker or tool action. The **User manual** link is in the chat header and site footer. If the launcher cannot load, **Get help** opens the manual directly.

Roll back the launcher by disabling `Blabbo__Help__Enabled`. To also stop direct visitor chat, use **Disable** for Blabbo Help in the dashboard.

## Maintain suggested screens

The site generates destinations from [BlabboSitemap](../Blabbo.Web/Help/BlabboSitemap.cs) and the account-authorized Razor page model. The Help iframe matches phrases from each new user question locally and suggests up to two keys. The [site shell](../Blabbo.Web/wwwroot/js/help-navigation.js) resolves those keys to navigation links. URLs and account IDs stay in the parent page. No model instruction, manual reindex, extra provider request or database change is needed to update the map.

When adding a screen, register a named destination, label and lower-case search phrases. Use server-generated page paths and a stable section ID. Add a selection step for ambiguous resources. Link to a GET view only. Never include credentials, callbacks or form actions. Keep the normal authorization checks on every destination.

Run `dotnet test Blabbo.Tests --filter FullyQualifiedName~HelpNavigationTests` and `python3 scripts/test-help-navigation.py`. Check the live editor with “Where do I change my model?” and “How do I add a knowledge source?” Verify the tab, library picker and signed-out sign-in return link. Same-page editor links retain the draft. Follow a cross-page link and reopen Help to verify the transcript. Sign out and verify the transcript is unavailable, including after Back.

## Update the manual

Update the Markdown through a PR whenever a user-facing feature changes. Deploy and fetch the exact live file. When a spare Knowledge library slot is available, index the new copy in a separate library, then preview it and switch the agent's library assignment and approval in one publish. Verify live citations before retiring the previous library. Otherwise, plan for a short chat knowledge outage while replacing the upload in place. The replacement becomes usable by Preview when indexed and by visitors after fresh approval and publication. The deployed manual link remains available while the new source indexes.
