# Claude handover: finish the private coaching pilot

> Historical handover for the original pilot. The owner's later automation request supersedes the Garmin-worker
> prerequisite and read/preview-only MCP boundary below. Follow [the automation handover](private-coach-automation.md)
> and [the current pilot contract](../private-coach-pilot.md) for the independent worker, separate write consent and
> four-tool interface. The single-owner, evidence, history and provider-data boundaries still apply.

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

1. **Done: exact-proposal approval handoff.** `preview_plan_change` returns a `reviewUrl` with the proof in the URL
   fragment. The app stores it for the tab and shows a review card on Home and Plan. The owner-only `POST .../review`
   repeats Apply's checks without writing. Only the owner's Apply writes, and history labels it as the assistant's.
   Covered by `An_assistant_proposal_opens_for_the_owner_to_review_and_changes_nothing_until_they_apply_it`, the MCP
   `reviewUrl` assertion and `pilot-proposal.test.tsx`. Still to check live: a real MCP client and the owner opening
   the link on a physical iPhone.
2. **Done: weekly orchestration through `IPersonalCoach.RunDueAsync`.** `PersonalCoachPilotTests` covers single-writer
   handover with retries, missing consent, a pilot pointed at another runner, a failed pilot save, which keeps the
   review and its single push and is retried on the next pass, and missing watch data. The worker opens a new DI scope
   on each tick, so a failed pilot save cannot leak tracked changes into a later save.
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
