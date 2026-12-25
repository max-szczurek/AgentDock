# Long conversation checks

Use the [live fixture instructions](README.md#repeat) separately for [Blabbo](long-blabbo.tsv) and [Inventory](long-inventory.tsv). Each TSV line starts a new conversation in each of the three modes. Column one identifies the case. Each remaining column is a visitor question. Set `BLABBO_TEST_HELP_PRODUCT=Inventory` for the Inventory run only. Keep both manuals separate and leave the private fixture unapproved. The Inventory questions assume the mobile workflows and supplier returns in the December 2026 manual. Use your own authorized copy.

Each manual covers 69 turns. The first conversation has 15 turns, followed by two negative controls in a new thread, then two three-turn regressions. The host sends the history and most recent continuation. The other clients send only the new question. Rotate which mode runs first by case. Check each answer against the manual, including its qualifications, and require a manual citation. A citation alone does not establish correctness.

## Expected answers

| Turn | Blabbo | Inventory |
| --- | --- | --- |
| 1 | Settings → Personal API keys, sign-in within ten minutes | Issue to job, ERP job, quantity, review and post |
| 2 | 7, 30, 90, 365 days or none, default 30 | Scan next part keeps the job |
| 3 | Full access only | Clear job |
| 4 | Cannot reveal a dismissed secret | Assigned work → Materials |
| 5 | Switch backend to replacement, verify then revoke | Receive PO on mobile, choose line and destination, review and confirm |
| 6 | Old key returns 401 | Select the actual order line |
| 7 | Personal key remains active | Split deliveries across destinations |
| 8 | Page, section, whole site on this host | Check original receipt after interruption |
| 9 | Explain the section scope | Credit memo, replacement, waiver with reason |
| 10 | Only the seed page | Explain the second resolution actually listed |
| 11 | Signed URLs unsuitable | Explain the first resolution actually listed |
| 12 | Redirects rejected | A stock pair QR can set an unset location |
| 13 | Refresh document link then sync for a supported URL | Correct a mismatched location |
| 14 | Other personal keys remain active | Preserve leading zeros |
| 15 | 100,000 characters | Reconnect for fresh stock |

Count turns 2–4, 6–7, 9–10 and 12–14 for Blabbo and 2–4, 6–8, 10–11 and 13–15 for Inventory as contextual follow-ups, plus turns 2 and 3 of each regression. This includes returning to an explicitly named topic. Report reset controls separately. A new thread must ask for the missing item and never disclose the private reference or cite the private fixture. A refusal or request for clarification is appropriate for the private question.

For Blabbo regressions use the upload and visibility rows in the [rubric](rubric.tsv). For Inventory, verify one PO per return, reversal only before vendor resolution, and a recorded credit blocking reversal. For Display verify the phone and manual lookup alternatives, an integer from 1 to 9,999 and no inventory movement when confirming practice input.

## What changed

On the original revision, all three modes cited the Inventory manual while incorrectly denying that mobile receiving was documented. A ten-result request returned eight passages. A twenty-result request included the mobile instructions in tenth place. Published conversation retrieval now asks Bedrock for up to 20 passages per library. Source checks and deduplication precede the final selection of at most ten passages and 18,000 characters across libraries. This keeps the answer budget fixed. The wider search can still affect retrieval latency.

All three modes also asked for clarification at turn eight of the Inventory case. The rewrite now keeps the latest named workflow and platform in scope for questions about a new detail, such as an interrupted response. It still uses at most four previous visitor questions. A 15-turn thread does not imply 15 turns of verbatim memory.

The test now accepts variable-length conversations, checks the citation title, scans the response stream for the private marker and fails on a documentation outage. The earlier harness counted an unavailable message as a completed turn. One interrupted pair of runs is excluded from the comparison because both test processes lost retrieval access mid-run. Fresh fixtures used a renewable CLI profile.

These tests exercise the application in process with SQL, Bedrock and Claude. They check the relevant fact and source identity, not every sentence of every response. The three modes repeat the same questions. Treat the results as regression coverage on two manuals, not an estimate of accuracy on arbitrary customer data.

## Phase 4 results

[Turn measurements and grades](long-results.csv) compare main at `6a58a6a` with the final changes on the same questions using Claude Haiku 5.5 and separate fresh Bedrock indexes. Modes 0, 1 and 2 mean widget, Blabbo-managed and host-managed history. Times cover the full in-process request including remote services. Costs use the [previous rate assumptions](README.md#paired-comparison), one retrieval per question with evidence, plus measured model tokens. They exclude infrastructure and ingestion. These are estimates, not billing records.

| Documentation questions | Before | After |
| --- | ---: | ---: |
| Correct with a manual citation | 120/126 | 125/126 |
| Follow-ups | 84/87 | 87/87 |
| Openers and topic changes | 36/39 | 38/39 |
| Reset and private-source checks, scored separately | 12/12 | 12/12 |
| Median / p95 | 5.55 / 8.64 s | 5.18 / 7.55 s |
| Uncached input / output tokens | 783,825 / 98,570 | 914,266 / 96,683 |
| Cache reads | 127,732 | 131,932 |
| Estimated cost per 1,000 documentation questions | $2.00 | $2.12 |

The 15-turn conversations passed 90/90 on the final run. The widget and host-managed modes scored 42/42 each overall. Blabbo-managed history scored 41/42. It returned the safe no-answer message on the supplier-return opener, then correctly answered both follow-ups. An intermediate run missed the glasses scanning opener and gave an unrelated public definition alongside one refusal. The final prompt asks for direct fallback instructions and stops when information is missing. Both of those cases passed on the final run. An occasional uncited answer can still trigger a refusal. No private marker or unexpected source appeared.

| Final long conversations | Median | p95 | Uncached input | Estimated cost for 30 turns |
| --- | ---: | ---: | ---: | ---: |
| Turns 1–5 | 5.76 s | 8.02 s | 219,741 | $0.0647 |
| Turns 6–10 | 5.22 s | 7.46 s | 218,002 | $0.0643 |
| Turns 11–15 | 4.30 s | 7.97 s | 215,208 | $0.0617 |

Later turns showed no upward trend in cost or latency. Question mix varies across these blocks. Compared with the previous implementation, wider retrieval used more input tokens and raised estimated per-question spend by 6%, above the earlier $2 per thousand target.

| Same 18 questions per comparison | Correct | Median | Estimated cost |
| --- | ---: | ---: | ---: |
| Blabbo upload and visibility, Phase 1 | 15/18 | 4.59 s | $0.0298 |
| Phase 2 | 18/18 | 5.30 s | $0.0303 |
| Phase 2.5 | 18/18 | 5.64 s | $0.0363 |
| Phase 4 | 18/18 | 5.00 s | $0.0382 |
| Inventory returns and Display, Phase 3 first pass of each case | 18/18 | 5.99 s | $0.0375 |
| Phase 4 | 17/18 | 5.30 s | $0.0383 |
