# Private coaching pilot

The owner-requested pilot adds a current race-time outlook and bounded changes to one runner's active private plan.
It is off by default and hidden from other runners. The Sunday worker saves suggestions on Home without an open conversation.
Every plan change needs the owner to accept it. There is no automatic plan writer or second review schedule.

This document describes the implementation, not evidence that the live owner's account or an external Claude client
has been connected. Live configuration, staging acceptance and external OAuth onboarding are separate rollout steps.

## Runner experience

Home and Plan show the private plan's **current training outlook**, with the saved goal shown separately. The Plan
screen has a disclosure for pilot consent, timed results, a before/after preview and revision history. Routine changes
keep the saved plan and session IDs: there is no need to replace the plan with a new JSON import.

The owner app reviews currently available recordings from the last 42 days automatically. A Strava race label,
or the owner's all-out rating on a continuous recording, supplies elapsed-time speed evidence without a new form.
Other plausible continuous efforts show their existing date, distance and elapsed time and ask only for the missing
hard-effort judgement. Easy, paused and mixed workouts still inform training coverage; they are not race benchmarks.
Explicit easy, incomplete or training-only feedback overrides an old hard-effort confirmation or provider race label.

A roughly 5 km result can support a **provisional marathon speed projection**, with wider uncertainty than longer
results. The minimum measured result is 3 km, subject to a maximum distance ratio of 8.5; projections beyond 4.25
are explicitly provisional. These are named heuristics, not physiological qualification standards. The estimate uses
a recency-weighted median of distance-adjusted elapsed times. Older conflicting results remain in the range.
Goals never change the estimate. A short result does not prove marathon durability.

The read-only training context includes complete-week recorded distance, long runs, assessed work, the owner's
RPE/pain and available heart-rate coverage/drift. Missing recordings never become missed workouts. Thin coverage
widens the slower end and withholds race-readiness claims, without changing the speed estimate. Two recent quality
completed sessions whose full prescribed work meets its pace guide and feel easier than their prescribed effort may support reviewing progression;
high effort or pain takes precedence. There is no automatic intensity or plan update.

The manual timed-result form remains an optional fallback. Source confirmation stores only an internal activity ID,
the owner's classification and optional effort, never copied Strava date/distance/time. Imported measurements and
conclusions are computed on read, are not stored in durable history, and disappear from the assessment after expiry,
deletion or disconnect. Home/Plan refetch on source/check-in changes, foreground and while visible; they invalidate
the projection immediately at the earliest source expiry. No imported snapshot is cached on the device. The owner
can clear their classification. Their own judgement is included in account export, without provider measurements.

The external MCP context continues to use only direct uploads and explicit manual pilot inputs. It excludes the new
imported training context, source classifications, synced measurements and any forecast derived from those sources.
The owner's Strava permission does not grant external assistant access to Strava data.

## Changes and limits

| Operation | Behavior |
|---|---|
| `EaseWeek` | Eligible future easy/long runs in the current or next week can become at most 15% shorter than the written plan. |
| `EaseSession` | One eligible quality session within the next 14 days becomes easy, retaining at least 85% of its written distance. |
| `CalibratePaces` | Preview a bounded Tempo/Interval pace adjustment from an owned hard result. At most 8 seconds/km from the written bands; owner approval in Taperday is required. |
| Undo | Restore an eligible previous revision only while its sessions are still future, unlogged and not superseded by a later overlapping revision. Undo is available to the owner, not an MCP tool. |

Calibration requires effort 8–10 and an elapsed-time result of at least 3 km from the last 42 days. Its direction and
size must be supported by the result's threshold estimate, within the eight-second bound. Repetition counts, measured
distances and durations stay fixed; a time-based step's estimated kilometres may change with its calibrated pace.

Past and current-day training, logged dates, owner adjustments, gym sessions, the race and the last 14 days before it
are protected. Dates and IDs remain stable. Repeated easing cannot compound below the 85% floor. The race goal and
Race pace band do not change. The same prescription feeds Plan, the personal calendar and structured-workout exports.

Every manual change starts with a read-only preview. Its protected token expires after 15 minutes and becomes stale
when the plan, evidence, consent, protected dates or runner-local day changes. Applying the same successful token again
returns the existing revision. A failed/stale preview must be refreshed; it does not overwrite newer work. Revisions
keep their before/after prescription and reason, appear in the account export and are deleted with the account.

### Suggestions and owner acceptance

Reviews run from Sunday 21:00 in the runner's profile time zone, with Monday morning catch-up. They save the review
and at most one suggestion for the next week. **Accept change** applies it; **Keep my plan** declines it. Reading a
review, receiving its push, connecting an assistant or completing a workout never accepts a change.

A run can meet its pace guide and still cost too much effort. A completed planned run rated at least two points above
its prescribed RPE is shown as high effort even if the watch pace was met or unavailable. One such day holds faster
recommendations, including a faster time-trial calibration. Two distinct high-effort days contribute an easing reason;
the existing recovery/repeated-week rules still decide whether to suggest easing. Missing ratings remain unknown,
and effort at the planned level is not a failure.

New effort or pain feedback can also withdraw an older faster-pace suggestion. Home shows **Review needed**, keeps
**Keep my plan** available and hides Accept for that increase. The accept endpoint independently rechecks current
feedback and rejects a stale increase without changing the plan or answering the saved suggestion. Correcting a rating
rechecks eligibility; the owner still has to accept before any eligible change is applied.

The former weekly-easing control and background writer are retired. The stored `AutoEase` field remains only for
compatibility with historical rows: context responses report it false, new attempts to enable it are rejected, and old
consent never permits an automatic write. Historical revisions remain in the audit and export. Assistant access can
still be enabled or revoked independently and grants only reads and previews.

## HTTP and MCP boundaries

The owner interface uses `/api/v1/me/private-coach-pilot` and its consent, benchmark, preview, apply and undo routes,
with normal runner authentication. Server settings, the authenticated runner and an active private plan determine
access; requests cannot choose a runner ID. Other runners and disabled configurations receive 404.

The optional official MCP SDK transport is stateless Streamable HTTP at `/mcp/coach`:

| Tool | Access |
|---|---|
| `get_coaching_context` | Consenting owner's private plan, own recent check-ins/RPE, first-party uploads and explicit benchmarks. Raw Garmin reviews are withheld. The personal owner can opt into six numeric weekly summaries (see below). |
| `preview_plan_change` | Read-only bounded `EaseWeek`, `EaseSession` or `CalibratePaces` proposal. |

These are the only two tools. MCP has no apply, undo, consent or benchmark mutation tool; every assistant proposal
requires owner approval in Taperday, and never grants automatic changes.

Each `preview_plan_change` result includes a `reviewUrl` for the owner: `{AppOrigin}/?view=home#pilot-proposal=…`.
The proposal travels in the URL fragment, which browsers never send to a server, so it stays out of request logs.
The app removes it from the address bar at once and keeps it in this tab's session storage for at most 15 minutes.
Home and Plan then show a "Suggested plan change" card. The card calls the owner-only
`POST /api/v1/me/private-coach-pilot/review`, which repeats Apply's checks without writing: signed-in owner, same
active private plan, same local day, unexpired proof and unchanged evidence. The card shows the reason, summary and
before/after sessions. Only the owner's **Apply this change** writes, through the existing apply endpoint. History
labels the change "Assistant". A link is never approval: another account gets 404, and a stale, expired, tampered or
already-applied proposal gets 409 and is forgotten.

No tool accepts arbitrary replacement plans, an approval flag, a runner ID or provider credentials. Cached Strava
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
incomplete/invalid enabled configuration rather than exposing an unprotected endpoint. Scheduled suggestions require
the [weekly Garmin coach configuration](personal-coach.md#switching-it-on-production-only), for the same runner.
The pilot adds no background worker, model calls, model API key or paid hosting service.

### Connecting an external client

The API publishes OAuth protected-resource discovery at
`/.well-known/oauth-protected-resource/mcp/coach`. This is resource metadata, **not** a new authorization server.
Entra issues and validates the delegated API token. Taperday does not implement dynamic client registration.

1. Register the intended external client in the configured Entra tenant, using that client's actual supported redirect
   URI and authorization-code flow with PKCE. Grant that client **only** the dedicated delegated `Coach.Mcp` API scope;
   never grant it the normal `Plans.ReadWrite` owner-app scope. Approval separation depends on this scope assignment.
2. Configure the client to request the API-qualified authorization scope and use the canonical resource URL. Confirm
   it obtains a token for the API audience from the configured issuer; a Strava or assistant-provider token will not work.
3. Test the actual client on staging with a consenting synthetic private-plan runner: initialize, list the two read-only
   tools, read context, preview easing, approve through the owner app, retry, revoke assistant access and verify MCP
   access is denied independently of owner approval for plan changes. Verify no MCP mutation tool exists and no calibration bypasses
   owner review. Verify raw reviews and all cached Strava data are absent. Check summary opt-in separately.
4. If a client requires dynamic registration or cannot use this Entra flow, leave MCP disabled and use the owner UI.
   An endpoint test is not proof that a Claude connection works.

No external client registration, production consent or authenticated live connection is implied by committing this code.

## Rollout and operation

1. Apply the additive EF migration through the normal deployment workflow. Run the full local `scripts/check.sh` and
   PR checks on synthetic/local data before merge; never point automated suites at staging or production runner data.
2. Deploy to staging first. Enable the pilot for a synthetic private-plan runner, leaving MCP off until OAuth setup is
   ready. Verify empty/known/stale evidence, separate goal and estimate, consent, preview/apply/retry/reload, preserved
   history, calendar/workout parity, undo and consent revocation. Check phone and desktop layouts and both themes.
3. Complete the real MCP client checks above if enabling the transport. Record that separately from protocol tests.
4. Use [how-we-ship.md](how-we-ship.md) for exact-SHA staging acceptance and production release. Once the build is
   accepted, configure only the intended production owner and verify the available-recording assessment.
   Confirm ambiguous hard efforts only when needed; do not copy cached measurements into manual results or auto-enable assistant access.
5. To pause the pilot, set `PrivateCoachPilot__Enabled=false` and `PrivateCoachPilot__Mcp__Enabled=false` and restart
   the API. Existing plan revisions remain, but the pilot UI/API stop. To pause external access
   only, disable MCP; owner UI and the separately configured suggestion-only weekly coach remain available.

Local tests establish deterministic rules, persistence, ownership and protocol behavior. They do not establish
production identity configuration, real external-client consent, physical iPhone behavior or the accuracy of a personal
race prediction. Record these limits with the release evidence.

### Empty outlook guidance

Home links to Plan's recent recorded efforts. Plan opens that disclosure and focuses its heading; when source review
is unavailable, it opens the manual fallback. No eligible hard evidence means no invented forecast. The rule text
explains distance, recency, elapsed time and intent. Automatic reviews remain suggestions, and every plan adjustment
still needs the owner's Apply. The six-week window and projection/range thresholds are transparent heuristics;
future changes need separate evidence and tests, rather than being described as guarantees.

## Personal ChatGPT setup

This is for the individual owner using their Garmin Personal API for noncommercial use only. Review the
[Garmin FAQ](https://developer.garmin.com/gc-developer-program/personal/personal-faq/) and the receiving
service's data controls before opting in. Never send Strava API records through MCP.

1. Use a synthetic staging owner. After reviewing disclosure, set PrivateCoachPilot__GarminAssistantRunnerId
   privately to that environment's pilot runner ID only if they choose to share the weekly metrics with every
   authorized coaching client. Unset to disable. Confirm the weekly worker is configured for the same runner.
   Assistant access must also be on. Only completed reviews for the current plan count. GarminWeeks null or
   omitted means off. An empty array means no matching reviews. Check week dates before drawing conclusions.
   Includes training load ratio, heart-rate change, sleep, HRV flags, pace at cap and dated session totals.
   No live feed, routes, credentials, private review text or synced Strava records.
2. In Plan > Private coach controls > Use with ChatGPT, check setup. The owner-only no-store
   GET /api/v1/me/private-coach-pilot/assistant-package returns the configured resource (null when disabled)
   and the assistant-filtered context. Download a snapshot for manual attachment if needed. Review the
   personal contents first. Revocation stops future reads but cannot recall copies.
3. Follow the Entra registration steps above. Run locally with Node 22+ using public identifiers only:
   `node scripts/check-coach.mjs "$RESOURCE" "$ISSUER" "$QUALIFIED_SCOPE"`.
   This tests the default Coach.Mcp configuration, public resource metadata, 401 challenge and OIDC S256
   discovery. If the tenant does not advertise S256 or registration is incompatible, stop. Do not disable
   bearer validation or claim PKCE support on behalf of an issuer. This check cannot prove token exchange.
4. In a supported ChatGPT web workspace use [custom MCP setup](https://developers.openai.com/plugins/quickstart/).
   Enter the configured HTTPS resource, choose OAuth and use the exact callback ChatGPT displays. Only proceed
   if compatible with the tenant's client registration. Do not paste tokens or secrets into chat.
   Install privately and ask ChatGPT to call get_coaching_context, compare dated weekly totals and report missing
   evidence. Test preview_plan_change on synthetic data, then revoke consent and verify both reads are denied.
   Only repeat on production after staging succeeds. Do not publish personal data or the pilot to a workspace.

## Optional weekly marathon progression

Use the same owner ID for PersonalCoach__RunnerId and PrivateCoachPilot__RunnerId, enable both services,
configure the existing Garmin reader and opt in to assistant access on the active private plan. The background
worker can suggest one extra easy kilometre or a 4 km marathon block within an existing simple long run.
Two qualifying weeks, recovery, distance, load, protected dates and taper checks apply. A recent designated
time trial of 10 km or longer plus a sustained marathon-pace long run can support a five-minute faster goal.
Accept on Home to change the saved goal and matching race pace steps. Manual MCP previews remain separate.
No scheduled process approves changes. Existing pace-only suggestions do not change the saved goal.

To enable an optional second opinion, explicitly match PrivateCoachPilot__GarminAssistantRunnerId to that owner
and set PersonalCoach__OpenAIModel and PersonalCoach__OpenAIKey in private server configuration. Use a model
supporting the Responses API. Keep keys out of the client and repository. This is separate from ChatGPT sign-in.
Only when a build qualifies, the worker sends two numeric Garmin summaries, workout metrics, trial results and
proposal type/target to OpenAI with store disabled. It sends no activity names, routes, free text or Strava data.
The model may endorse or hold a proposed increase. It cannot supply arbitrary edits. Missing configuration,
timeouts and unrecognised responses retain local rules and label the suggestion accordingly. Verify live delivery
separately with a synthetic owner, a revoked consent case and a provider outage.
