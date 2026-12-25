# Knowledge follow-ups pilot

An operator can opt in an agent with `Blabbo__Knowledge__FollowupAgents__0=<published-agent-guid>` in App Service. Remove that setting to roll back. The default list is empty. Existing library access, approval, identity and model restrictions still apply. No database migration or client contract change is required.

For likely follow-ups Blabbo sends up to four recent user questions (1,000 characters each) and the current question to a tool-free call using the selected model. Short standalone messages generally skip it. Detection uses English cues. Long messages also use this step to avoid searching only the first 500 characters. The current question is bounded to its first and last 2,000 characters for rewriting. The final answer receives the full current question and a search interpretation, with newly retrieved evidence. Ambiguous or invalid rewrites request clarification. Earlier assistant answers, documents, tool outputs and attachments are excluded from rewriting. Hosts that own history must supply prior user messages. The host controls their provenance. This does not change history for tool-enabled fallback.

## Paired comparison

Both runs used the same 10 three-turn conversations per mode with an isolated SQL database, a freshly indexed Blabbo manual, one unapproved synthetic file, live Bedrock managed retrieval and Claude Haiku 5.5. The application ran in process. Times include remote service calls through the last response byte, excluding setup and browser transit. The baseline used 88992fd. After starting the Phase 2 run we added a redundant SQL account predicate and guarded short substring selection for the in-memory test provider. The SQL suite covers these changes.

| Measure | Phase 1 | Phase 2 |
| --- | ---: | ---: |
| Widget follow-ups | 14/20 | 18/20 |
| Blabbo-managed hosted follow-ups | 14/20 | 17/20 |
| Host-managed follow-ups | 13/20 | 16/20 |
| All follow-ups | 41/60 | 51/60 |
| Opening questions | 24/30 | 29/30 |
| All turns with a manual citation | 90/90 | 89/90 |
| Follow-up median / p95 | 4.77 / 6.54 s | 5.34 / 7.59 s |
| All-turn median / p95 | 5.01 / 7.14 s | 5.44 / 7.75 s |
| Claude calls | 90 | 147 |
| Uncached input / output tokens | 223,596 / 67,837 | 235,148 / 75,053 |
| Cache read / write tokens | 94,429 / 1,061 | 94,429 / 1,061 |
| Estimated retrieval + model cost | $0.1474 | $0.1521 |

[Paired measurements](comparison.csv) use one-based turn index k. A pass requires a correct applicable answer and manual citation. A list counts if it explicitly answers the intended question. Grading was manual against the [rubric](rubric.tsv). Each prompt ran once per mode. Fresh indexes, model variability and service latency can change outcomes. In particular, no opening turn used a rewrite. Do not attribute opening gains to memory.

Fourteen follow-ups improved, four regressed. All modes now resolved the Word size limit, widget path, newest reset link and fixed history owner. All missed login-protected crawling and regressed on removing an Anthropic key. Host-owned history also missed single-page crawling. Only the widget recovered the 40-message limit. One host-owned opening returned unavailable. No private test marker appeared. Keep the pilot narrow until each mode meets 18/20 and regressions are understood.

Estimated costs assume one [Bedrock Retrieve](https://aws.amazon.com/bedrock/pricing/) per turn at $0.001 and [Haiku 5.5](https://platform.claude.com/docs/en/models/haiku-5-5/overview) at $0.10 input, $0.50 output, $0.01 cache read and $0.125 five-minute cache write per million tokens. Excludes infrastructure, storage, setup, retries and taxes. No invoice reconciliation.

## Repeat

Use the live manual upload fixture with disposable SQL, scoped AWS credentials, a new upload library GUID, service and retrieval roles, Claude test key and the manual path. Set BLABBO_TEST_HELP_QUESTIONS to the absolute path of [cases.tsv](cases.tsv) and BLABBO_TEST_FOLLOWUP_OUTPUT to a new private JSONL file. Run `dotnet test Blabbo.Tests --filter FullyQualifiedName~LiveKnowledgeFollowups`. Mode numbers 0, 1 and 2 represent widget, managed and host respectively. Keep raw transcripts private. Remove the disposable AWS index, objects, roles and SQL database afterwards.
