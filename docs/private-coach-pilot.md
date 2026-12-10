# Private coaching pilot

The owner-requested pilot adds a current race-time outlook and bounded changes to one runner's active private plan.
It is off by default, hidden from other runners, and separate from the retired AI chat/provider feature. Taperday does
not call an AI provider or store conversations. A private review worker checks the owner's recorded feedback every
15 minutes and can progress, hold or ease training without Garmin coaching access or an open assistant. A connected
MCP assistant can also make separately consented bounded changes in place.

This document describes the implementation, not evidence that the live owner's account or an external Claude client
has been connected. Live configuration, staging acceptance and external OAuth onboarding are separate rollout steps.

## Required weekly-review follow-up

The owner now requires a Sunday evening/end-of-week review that prepares the next training week using recordings
primarily, with optional feedback as context. The current implementation below remains feedback-led and can apply
midweek. The [weekly recording-led implementation contract](design/private-coach-weekly-review.md) supersedes that
cadence/evidence design as the required next work; it is not a claim that the new behavior is implemented.

## Runner experience

Home and Plan show the private plan's **current training outlook**, with the saved goal shown separately. The Plan
screen has a disclosure for pilot consent, timed results, a before/after preview and revision history. Routine changes
keep the saved plan and session IDs: there is no need to replace the plan with a new JSON import.

Plan also explains the current **Progress / Hold / Ease** assessment. This is a training-dose decision, separate from
the race-time outlook. A comfortable interval workout does not invent a new marathon prediction. When the app is visible,
the pilot refreshes each minute, after feedback changes and on returning to the app. A background plan change updates
the displayed prescription; late reads cannot undo a newer write or cross an account/plan boundary.

The outlook uses only hard races or benchmarks explicitly recorded in the pilot, measured by **elapsed time** at
reported effort 8–10. Results must be from the last 42 days, at least 3 km, and close enough to the target distance
(a half marathon needs roughly 5 km or longer; a marathon roughly 10 km or longer). Estimates currently support races
from 5 km to the marathon. Easy runs, Strava moving-time averages and the target goal do not establish current fitness.

The estimate uses the median of distance-adjusted result times with a heuristic range that widens with sparse, older,
more distant or conflicting evidence. It is not a statistical confidence interval or a guaranteed finishing time.
Confidence is low unless several recent, sufficiently comparable results agree. With insufficient evidence the banner
asks for a recent timed result and shows no invented forecast. Deleting a result recalculates the outlook. The outlook
never rewrites the goal, race pace or plan by itself.

## Changes and limits

| Operation | Behavior |
|---|---|
| `EaseWeek` | Eligible future easy/long runs in the current or next week can become at most 15% shorter than the written plan. |
| `EaseSession` | One eligible quality session within the next 14 days becomes easy, retaining at least 85% of its written distance. |
| `ProgressSession` | After repeated comparable comfortable successes, make one upcoming workout's work reps 3 seconds/km quicker. Keep measured reps, distances/durations, warm-up, recovery and cool-down. |
| `EaseIntensity` | After repeated work-target misses, make the next comparable work reps 3 seconds/km easier, retaining the quality workout. |
| `CalibratePaces` | Preview a bounded Tempo/Interval pace adjustment from an owned hard result. At most 8 seconds/km from the written bands; owner approval in Taperday is required. |
| Undo | Restore an eligible previous revision only while its sessions are still future, unlogged and not superseded by a later overlapping revision. Undo is available to the owner, not an MCP tool. |

Calibration requires effort 8–10 and an elapsed-time result of at least 3 km from the last 42 days. Its direction and
size must be supported by the result's threshold estimate, within the eight-second bound. Repetition counts, measured
distances and durations stay fixed; a time-based step's estimated kilometres may change with its calibrated pace.

Individual intensity steps are at most 2% of current pace and stay within 10% of the written workout across repeated
changes. These session targets are separate from global zone calibration. A duration-based rep keeps its seconds; its
estimated kilometres can change slightly with pace. No extra reps or harder recovery are added. Easy runs, strides,
hills, races and effort-only work are never used as interval-progression evidence.

Past and current-day training, logged dates, owner adjustments, gym sessions, the race and the last 14 days before it
are protected. Dates and IDs remain stable. Repeated easing cannot compound below the 85% floor. The race goal and
Race pace band do not change. The same prescription feeds Plan, the personal calendar and structured-workout exports.

Every manual change starts with a read-only preview. Its protected token expires after 15 minutes and becomes stale
when the plan, evidence, consent, protected dates or runner-local day changes. Applying the same successful token again
returns the existing revision. A failed/stale preview must be refreshed; it does not overwrite newer work. Revisions
keep their before/after prescription and reason, appear in the account export and are deleted with the account.

### Automatic progression, holding and easing

Four independent permissions start off: assistant access, automatic easing, automatic progression and assistant writes.
`AutoEase` permits recovery changes; `AutoProgress` permits earned intensity increases. Neither requires assistant
access or an open conversation. `AssistantApply` additionally permits the connected assistant to apply exact reviewed
proposals and stated travel. Assistant progression requires both write and progression consent. Existing consent JSON
never grants the new progression permission. Revoking assistant read access also clears assistant writes, while the
owner's independently chosen background permissions remain unchanged.

The worker runs at startup and every 15 minutes. It uses the runner's local week for a single automatic revision budget,
shared with assistant writes. The rules assess the runner's own feedback:

- **Progress:** two distinct comparable paced quality days in the last 21 days, marked Done and explicitly confirmed
  on target, at least two RPE points below each session's prescribed effort. Recovery must be consistent, with no
  recent pain, missed targets, cut-short/easy-swapped runs or unusually hard feedback. The next written workout must
  not already demand more work or a faster pace. Cutbacks, taper and weeks with more than 10% planned volume growth
  over a preceding full week block extra intensity. This also protects travel-return weeks.
- **Ease work pace:** two recent work-target misses or cut-short/easy-swapped comparable quality sessions in the last
  seven days can ease work pace by 3 seconds/km, keeping the reps and recovery. If the next written workout is already
  easier than the failed work, hold that adjustment rather than stacking another reduction.
- **Ease for fatigue:** two distinct recent days at least two effort points above prescription can replace an eligible
  upcoming quality run with conversational running, otherwise shorten eligible easy/long runs this week, within the
  existing 15% written-distance floor. An optional recent Garmin ease review remains an additional recovery signal.
- **Hold:** missing or unconfirmed evidence, a single good/bad run, mixed recent results, already planned progression
  or recovery, protected dates and reached bounds do not justify another change. An unknown target answer is not a miss.

After a private paced quality workout, the runner can answer **Did you complete the work reps on target?** alongside
RPE. Yes / Not all / Not sure is the runner's own report. Only work reps count; easy recoveries are fine. A plain tick,
whole-run average, GPS-aligned recovery slice, easy run or unverified synced recording cannot confirm interval success.
The optional nullable answer survives save, edit, offline retry, reload and export. It is not copied from a provider.

Evidence used for an intensity adjustment is consumed, including owner-applied intensity proposals, so the same two
runs cannot repeatedly ratchet pace. Undo does not re-enable consumed evidence. A fresh assessment is required at preview
and apply, and changing the target-completion answer invalidates an earlier preview. A failed save can retry safely.

This runs in Taperday's existing API host. It needs no `PersonalCoach:Enabled`, Garmin key, model key, scheduled Claude
conversation or new paid service. MCP is the assistant connection; the worker supplies the unattended execution. The
race goal, race pace and calendar stay owned by the runner, and general/public plans remain unaffected.

## HTTP and MCP boundaries

The owner interface uses `/api/v1/me/private-coach-pilot` and its consent, benchmark, preview, apply and undo routes,
with normal runner authentication. Server settings, the authenticated runner and an active private plan determine
access; requests cannot choose a runner ID. Other runners and disabled configurations receive 404.

The optional official MCP SDK transport is stateless Streamable HTTP at `/mcp/coach`:

| Tool | Access |
|---|---|
| `get_coaching_context` | Consenting owner's private plan, own recent check-ins/RPE and target confirmations, current training assessment, first-party uploads and explicit benchmarks. The Garmin-derived weekly review is withheld. |
| `preview_plan_change` | Read-only `EaseWeek`, `EaseSession`, `ProgressSession`, `EaseIntensity` or `CalibratePaces` proposal. Intensity proposals must match the current evidence-backed assessment and target session. |
| `apply_plan_change` | Writes the exact unexpired assistant proposal only with separate `AssistantApply` consent; progression also requires `AutoProgress`. Calibration always requires owner review. Weekly automatic budget, freshness, concurrency and idempotency checks still apply. |
| `set_training_availability` | With separate write consent, applies owner-stated travel as rest to eligible future runs within the next 14 days, before the protected taper. Reuses the existing travel/restore rules; preserves the plan, benchmarks, gym, history and dates. No catch-up mileage or later-week rebuild. |

These are the four tools. MCP has no consent, undo, benchmark-authoring, goal-changing or arbitrary replacement tool.
Read/preview consent and background permissions do not grant assistant writes. The owner must explicitly enable
`AssistantApply` in the app, and `AutoProgress` for unattended increases. Legacy consent JSON without either new field defaults to false. Travel adjustments keep
the stated reason and assistant attribution in Changed days ahead and account export, with the existing Restore
action. Calibration and unsupported larger changes are never silently approved by a tool.

Each `preview_plan_change` result includes a `reviewUrl` for the owner: `{AppOrigin}/?view=home#pilot-proposal=…`.
The proposal travels in the URL fragment, which browsers never send to a server, so it stays out of request logs.
The app removes it from the address bar at once and keeps it in this tab's session storage for at most 15 minutes.
Home and Plan then show a "Suggested plan change" card. The card calls the owner-only
`POST /api/v1/me/private-coach-pilot/review`, which repeats Apply's checks without writing: signed-in owner, same
active private plan, same local day, unexpired proof and unchanged evidence. The card shows the reason, summary and
before/after sessions. Without standing write consent, only the owner's **Apply this change** writes. History
labels the change "Assistant". A link is never approval: another account gets 404, and a stale, expired, tampered or
already-applied proposal gets 409 and is forgotten.

No tool accepts arbitrary replacement plans, an approval flag, a runner ID or provider credentials. Caller-supplied
`approved=true` cannot substitute for stored owner consent. Cached Strava
activities and derived Strava summaries are not included in the coaching context. Only the owner's direct uploads and
explicit pilot inputs are used. Do not add synced Strava data to these DTOs or tool payloads.

MCP uses the existing Entra JWT validation, with a **dedicated delegated scope** distinct from the browser app's
`Plans.ReadWrite` scope. Tokens must have the right API audience, trusted issuer, expiry and scope, belong to the one
configured owner, and pass live assistant-consent checks even for initialization/tool listing. An MCP-scoped token
cannot call normal runner endpoints, including owner approval routes, even if it also carries the normal app scope.

The boundary checks canonical HTTPS host and exact allowed browser origins before handling MCP or its resource
metadata. Credentials are accepted in the Authorization header, not query strings. Responses are no-store; there is
no MCP session cookie and SDK argument/result logging is suppressed. Do not log preview tokens, auth headers, account
IDs or tool payloads.

## Runtime settings

Keep values in the environment's private App Service configuration, never in Git, PR descriptions or test fixtures.
Use a dedicated synthetic runner for staging and the intended owner's private ID only in production settings.

| Setting | Value / default |
|---|---|
| `PrivateCoachPilot__Enabled` | `false`; enable only for the intended environment. |
| `PrivateCoachPilot__RunnerId` | One Taperday `Runners.Id`; no default. |
| `PrivateCoachPilot__Mcp__Enabled` | `false`; independent of the Plan/banner pilot. |
| `PrivateCoachPilot__Mcp__ResourceUri` | Canonical public HTTPS API URL ending exactly in `/mcp/coach`. |
| `PrivateCoachPilot__Mcp__AuthorizationServer` | Exact trusted Entra issuer URL used by API bearer validation. |
| `PrivateCoachPilot__Mcp__Scope` | `Coach.Mcp`; JWT `scp` value, distinct from `AzureAd__Scope`. |
| `PrivateCoachPilot__Mcp__AuthorizationScope` | API-qualified OAuth scope; defaults to `api://{AzureAd:ClientId}/Coach.Mcp`. Set explicitly if the API uses another application ID URI. |
| `PrivateCoachPilot__Mcp__AllowedOrigins__0` | Optional exact HTTPS browser origin; add indexed entries for each approved origin. Server clients need not send an Origin header. |
| `PrivateCoachPilot__Mcp__AppOrigin` | Owner app origin used in review links; defaults to `https://taperday.run`. Set the staging web origin on staging. |

The runner also needs `PrivatePrescriptionsEnabled`, an active private plan and current privacy consent for writes.
Existing `AzureAd` authentication and durable Data Protection configuration remain required. MCP startup refuses an
incomplete/invalid enabled configuration rather than exposing an unprotected endpoint. The private worker needs no
Garmin configuration. It runs within the existing API host and adds no model calls, model API key or paid hosting service.

### Connecting an external client

The API publishes OAuth protected-resource discovery at
`/.well-known/oauth-protected-resource/mcp/coach`. This is resource metadata, **not** a new authorization server.
Entra issues and validates the delegated API token. Taperday does not implement dynamic client registration.

1. Register the intended external client in the configured Entra tenant, using that client's actual supported redirect
   URI and authorization-code flow with PKCE. Grant that client **only** the dedicated delegated `Coach.Mcp` API scope;
   never grant it the normal `Plans.ReadWrite` owner-app scope. Approval separation depends on this scope assignment.
2. Configure the client to request the API-qualified authorization scope and use the canonical resource URL. Confirm
   it obtains a token for the API audience from the configured issuer; a Strava or assistant-provider token will not work.
3. Test the actual client on staging with a consenting synthetic private-plan runner: initialize and list four tools.
   With read consent only, apply requires owner review and availability is denied. Enable separate write consent;
   apply bounded easing and owner-stated travel. Separately enable progression, record two synthetic qualifying quality
   results, verify Progress / Hold / Ease and an intensity update, retry, then revoke permissions and verify the boundary.
   Revoking read access denies MCP entirely, independently of background progression/easing. Verify calibration still needs
   owner review and Garmin-derived reviews/cached Strava data remain withheld.
4. If a client requires dynamic registration or cannot use this Entra flow, leave MCP disabled and use the owner UI.
   An endpoint test is not proof that a Claude connection works.

No external client registration, production consent or authenticated live connection is implied by committing this code.

## Rollout and operation

1. Apply the additive EF migration through the normal deployment workflow. `TargetsMet` adds one nullable boolean
   column to `SessionCheckIns`; existing records stay unknown. New consent fields use existing JSON storage. Run the full local `scripts/check.sh` and
   PR checks on synthetic/local data before merge; never point automated suites at staging or production runner data.
2. Deploy to staging first. Enable the pilot for a synthetic private-plan runner, leaving MCP off until OAuth setup is
   ready. Verify empty/known/stale evidence, separate goal and estimate, consent, preview/apply/retry/reload, preserved
   history, calendar/workout parity, undo and consent revocation. Check phone and desktop layouts and both themes.
3. Complete the real MCP client checks above if enabling the transport. Record that separately from protocol tests.
4. Use [how-we-ship.md](how-we-ship.md) for exact-SHA staging acceptance and production release. Once the build is
   accepted, configure only the intended production owner, let them opt in and enter an explicit recent hard result.
   Do not silently copy Strava moving-time history into the forecast or auto-enable assistant access.
5. To pause everything, set `PrivateCoachPilot__Enabled=false` and `PrivateCoachPilot__Mcp__Enabled=false` and restart
   the API. Existing plan revisions remain, but the pilot UI/API and automatic writer stop. To pause external access
   only, disable MCP; owner UI and separately consented background progression/easing remain enabled.

Local tests establish deterministic rules, persistence, ownership and protocol behavior. They do not establish
production identity configuration, real external-client consent, physical iPhone behavior or the accuracy of a personal
race prediction. Record these limits with the release evidence.
