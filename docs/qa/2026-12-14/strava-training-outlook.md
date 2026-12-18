# Private owner recording assessment

Scope: automatic, transient use of available Strava recordings in the configured owner's private training outlook.
Plan changes remain suggestions requiring owner acceptance. No external AI call, new MCP permission or automatic
plan writer is introduced. All fixtures are synthetic; SQL is a generated-credential disposable loopback container.
No production data or live provider account was used.

## Sequence coverage

| Journey | Evidence |
|---|---|
| Declared race → GET → forecast, no invented RPE | Domain and owner API; elapsed time, cache-bound provider label |
| Unknown continuous effort → confirm RPE → save → reload | Actual panel/hook/client, browser and SQL/API; only activity ID, classification and RPE persisted |
| Failed save → retained choice → retry / repeated POST | UI/browser retains effort; SQL confirms failure did not save and repeated success creates one classification |
| Confirmation → easy or incomplete check-in | Domain/API invalidate hard evidence on the next read; existing plan stays intact |
| Source expiry → pending/failed refresh | Hook/browser immediately hide old projection; API excludes lapsed recording |
| Already-expired HTTP response / clock skew | Hook rejects it without a zero-delay refresh loop; retry stays explicit |
| Disconnect with stale rows → fresh read | API/browser remove provider evidence while retaining manual benchmarks |
| Source list changes → Home refresh → reopen Plan | Actual Home and Plan components re-read evidence; missing source is not a missed workout |
| Competing GET / successful feedback POST | Late read cannot overwrite the successful response |
| Owner/account/plan switch | Existing hook boundary tests abort stale reads and hide prior owner/plan data |
| Foreign/expired/mixed/invalid confirmation | Owner API rejects it; pilot-off, other-owner and anonymous gates remain enforced |
| All work within pace guide but felt too hard | Domain holds/reviews recovery rather than progressing; pain overrides positive pace evidence |
| Two complete comfortable quality sessions | Domain offers review-progression advice only; missing RPE never implies comfortable effort |
| Partial interval set → comfortable RPE | Regression reproduces and prevents a progression suggestion from only the completed reps |
| Manual fallback / short benchmark | Manual form retained; 5 km marathon result is provisional, with distance/coverage uncertainty |
| Source metadata → sync → SQL | Real sync runner with fake provider retains race label in expiring activity metadata |
| Owner app → assistant context | SQL/service test excludes imported context, IDs, source feedback and source-derived outlook from MCP context |
| Export / durable state | Account export includes only own classification fields; no source metrics copied to pilot benchmarks or revisions |
| Responsive / keyboard / accessibility | Browser opens evidence with keyboard focus; both themes at 320/390/820/1440; scoped WCAG audit and screenshots |

## Local validation

Focused checks completed: 84 domain tests, 35 API/provider tests against disposable SQL, 41 private-coach UI tests,
and 10 Chromium panel journeys. Backend formatting, TypeScript and lint passed. The final complete
`scripts/check.sh` and PR CI results are recorded in the pull request after completion. Focused checks alone are
not permission to merge or release.

The additive migration adds `Activities.ProviderRace` (false by default) and `SavedPlans.PilotRecordingFeedback`
(empty JSON by default). Existing data does not become a race automatically; provider refresh supplies its label.

## Remaining rollout boundaries

This evidence establishes deterministic rules, isolated persistence and emulated browser behavior. It does not
establish physical iPhone behavior, actual Strava delivery, an external Claude OAuth connection, or the accuracy of
an individual race prediction. The forecast/range and training-coverage thresholds are transparent heuristics.
Staging acceptance for the exact deployed SHA and the owner's production approval remain separate release steps.
This work does not configure accounts, send notifications, change the owner's plan or deploy production.
