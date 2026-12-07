# Claude handover: finish the private coaching pilot

Continue from this implementation branch. The original product brief is [PR #360](https://github.com/Menzi-Thami/start-line/pull/360).
The implementation starts from staging `d3d2510830f1a9b4364cf21ceb669b65db8375c0`, including #359's effort-only workouts.
Do not restart from the retired #294 feature. Read [AGENTS.md](../../AGENTS.md), [CLAUDE.md](../../CLAUDE.md),
[testing.md](../testing.md), [how-we-ship.md](../how-we-ship.md) and [private-coach-pilot.md](../private-coach-pilot.md).

## Implemented

- Disabled-by-default pilot for one configured owner and their active private prescription; other accounts receive 404.
- Owner HTTP/UI controls for independent assistant access and weekly easing consent, explicit hard elapsed-time results,
  read-only previews, exact apply, revision history and guarded undo.
- Expiring, protected preview proofs bind owner, plan/version, evidence, protected dates and local day. Lost-response
  retries are idempotent. Past/today, race, taper, gym, logged sessions and owner adjustments are protected.
- Bounded easing retains at least 85% of the written distance. Evidence-supported Tempo/Interval calibration is bounded
  to eight seconds/km from the written bands; measured repetitions, distances and durations stay fixed. Race goal and
  Race pace remain unchanged. Eased instructions and quoted calibrated paces update with the steps.
- The existing Monday Garmin worker invokes the pilot's consent-gated easing after saving its review and handling
  notification delivery. There is no second worker. Automatic adaptation requires the existing coach configuration
  and a successful review for the same owner; missing Garmin data does not trigger an independent scheduler.
- Compact Home/Plan banner separates the goal from a current estimate, planning range, confidence and dated evidence.
  Only qualifying explicit hard elapsed-time results from the last 42 days count. No invented forecast from an easy
  run, the goal, stale results or Strava moving-time averages. Riegel extrapolation and range limits are explicit.
- Official SDK Streamable HTTP MCP at `/mcp/coach`, dedicated Entra scope, issuer/audience/expiry/owner/consent checks,
  canonical HTTPS/origin validation and protected-resource discovery. Exactly two read-only tools:
  `get_coaching_context` and `preview_plan_change`. No MCP apply, undo, consent or benchmark mutation tool.
- Garmin-derived weekly reviews and automatic revision details are withheld from assistant context. Cached Strava
  data, provider credentials and raw health streams are not sent. Owner-entered check-ins/benchmarks and first-party
  upload summaries are the context sources; preserve these disclosure boundaries.
- Additive `PrivateCoachPilot` EF migration, account export fields, API schema and synthetic domain/API/MCP/UI tests.

## Remaining tasks, in order

1. **Complete the exact-proposal approval handoff.** The MCP preview returns before/after plans and a protected token,
   but the owner UI currently has no way to open that exact assistant proposal. The temporary fallback is manual
   recreation in Plan controls. Add a secure owner review entry point and app affordance/link that rechecks the same
   token and shows its reason/evidence/diff before Apply. A link or token is never approval. Keep auth/provider tokens
   out of URLs/logs, bind the proposal to the authenticated owner/active plan, and retain expiry/staleness checks.
   Test read-only MCP preview → owner review → explicit Apply → reload/calendar/FIT → history/undo, with changed
   evidence, account switches, expired/stale proofs and retry. Do not restore an MCP mutation tool.
2. **Verify the final weekly orchestration through its real entry point.** Focused tests exercise the easing service;
   add/confirm `IPersonalCoach.RunDueAsync` coverage for pilot consent, same-owner configuration, successful weekly
   review, completed-review retry, failed pilot persistence, missing Garmin data and push failure. A pilot failure
   must not erase the saved review, send duplicate notifications or let pending changes leak into a later save.
   Preserve the existing weekly worker's claims/retries and all non-pilot behavior. Do not add a second scheduler.
3. **Run the complete final validation.** Run `scripts/check.sh` against a disposable local test SQL database, plus all
   PR CI checks. The earlier full local run was interrupted during formatting; it did **not** establish a full-suite
   pass. Some focused results preceded the final read-only MCP/weekly-worker correction; use the PR's latest results
   and rerun on the final head. Verify zero build warnings, formatting, architecture, migration/model agreement,
   generated schema, account export/deletion and effort-only workout preservation. Update the PR with exact SHA,
   counts, sequence coverage and remaining gaps. Test fixtures/screenshots must remain synthetic.
4. **Finish live onboarding and staging acceptance.** Runtime flags remain off and no real plan was imported or
   modified. Configure a synthetic staging owner, durable Data Protection and the required Entra client/PKCE flow;
   grant that external client only `Coach.Mcp`, never the owner app scope. Test actual client initialization, the two
   tools, approval handoff, independent revocation, foreign owner/wrong scope, and withheld provider data. Protocol
   tests do not establish that Claude can complete this OAuth flow. Check a physical iPhone and actual provider
   integration before claiming release readiness. Keep private IDs, keys, measurements and screenshots out of Git.

## Current validation and release boundary

Focused automated tests and responsive synthetic screenshots exist in the branch. Their latest results and CI status
belong in the implementation PR; do not infer a green final head from the existence of tests. Emulated phone layouts
do not establish physical iPhone behavior or forecast accuracy.

Keep the PR open for review. Do not merge, deploy, enable the real owner or alter their personal plan as part of this
handover. After the remaining work and staging acceptance, use the normal owner-directed release process.

## Prompt for Claude Code

> Continue this PR from its current head. Read `docs/handovers/private-coach-pilot-implementation.md` and the linked
> project guidance. Preserve and finish the implementation: complete the exact MCP-preview-to-owner approval
> handoff, verify the existing weekly coach orchestration and failure isolation, then run the full local checks and
> PR CI with synthetic data. Keep MCP read/preview only, independent consent, evidence-based outlook and all history,
> taper and effort-only protections. Report the final SHA, results and live onboarding/physical-device gaps. Do not
> restart the feature, expose provider data, merge, deploy or modify the real runner's plan.
