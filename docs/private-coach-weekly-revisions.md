# Private marathon coach — implementation handover

## Start here

Historical implementation brief. For current source findings and remaining work, see the
[1 January adaptive-engine audit](qa/2027-01-01/adaptive-engine/audit.md). In particular, gym adaptation is not implemented:
the current weekly guard refuses gym edits, and the runtime assessment has speed, endurance and recovery reads.

Continue on this draft branch against staging. Implement the work below, add real application tests and update this PR. Do not stop at a design or a mock card. Base reviewed at 801f35c after #386 and #387. This handover and its synthetic examples are scaffolding. They do not change a runner's prescription.

The owner authorises replacing the engine for **one explicitly configured private prescription**. Keep public plans, the ordinary coach and other runners unchanged. There is no public AI chat. The weekly worker must initiate recommendations without a prompt, a new file upload, or a ChatGPT reminder. Acceptance in Taperday is the write boundary. Never auto-accept. Use metric units, seconds/km and timed splits. All examples below are synthetic test inputs, not prescriptions or live results.

Read AGENTS.md, CLAUDE.md, docs/testing.md, docs/qa/test-accounts.md, docs/how-we-ship.md and docs/private-coach-pilot.md. Reconcile outdated statements in CLAUDE.md and docs/personal-coach.md about provider calls. The public chat is retired. The owner-only background provider already exists and is optional.

## Progress (25 Dec 2026)

Landed on this branch, behind `PersonalCoach__WeeklyPlans` (off by default):

- [x] Three pure assessments and a versioned, coordinated weekly proposal (`WeeklyAssessments`, `WeeklyProposal`, `WeeklyPlanner`).
- [x] One validator for rules and provider candidates (`WeeklyProposalRules`): future unchanged sessions only, recent-not-historical
  baseline, 2 km / 10% long-run and weekly growth caps, no volume and intensity rise together, no back-to-back hard days, taper
  and missing data allow no increase, recomputed weekly totals must match, whole candidate rejected on any failure.
- [x] Five long-run formats with explicit pace bands on every step, chosen by the matrix; never quality on consecutive weekends.
- [x] Goal outlook kept apart from estimate, confidence and test pace; unreachable qualifying sessions surfaced as gaps.
- [ ] Narrow gym operation: current weekly proposals reject gym edits; a scoped lower-body operation remains to be built.
- [x] Worker integration with the owner's consent gate, a strict-schema Responses API adapter, reason-code logging and rules fallback.
- [x] Atomic accept (one revision, idempotent double tap, 409 on stale/changed plan or new pain), decline, and undo of the whole bundle.
- [x] Home card: summary, rationale, outlook, before/after diff with new steps, Accept changes / Keep current plan, history with undo.
- [x] Tests: 20 domain cases mapped to the acceptance file, 5 provider-adapter cases (exact allowlist, 429, outage, refusal,
  malformed, timeout, unknown reference), 4 SQL journeys (bundle accept/undo with a second runner, decline, stale after logging,
  kill switch), 4 client cases.

Added on 25 Dec (second pass):

- [x] Rep-by-rep speed reads (reps found, spread, fade, recoveries) feeding the speed assessment.
- [x] Optional soreness, illness and cramp answers on the owner's post-run form, feeding recovery (migration `CoachFeedbackAndWatchExports`, additive).
- [x] Explicit `timeTrial` session metadata, with title matching kept only as the fallback for older plans.
- [x] Gym `sets` stored and shown. Adapting sets or time in weekly proposals remains unimplemented.
- [x] Provisional post-run feedback on Home, refreshed on every check-in change.
- [x] Watch-download tracking and warnings on recommendations and accepted changes.
- [x] Playwright journey (`client/e2e/weekly-plan.spec.ts`) and screenshots in `docs/qa/2026-12-25/weekly-plan/`.

Dropped by the owner: nutrition capture (fuel maths stay, unused).

Still open:

- [ ] Live check on staging: needs this branch on staging (a merge) plus staging coach settings and a synthetic Garmin source.
- [ ] Regenerated `api-schema.ts` (the local API needs a database to start; types are hand-written meanwhile).
- [ ] Scheduling a feasible qualifying test as an edit (gaps are shown as text), outlook on weeks without edits, pilot/MCP views agreeing with the weekly verdict.

## Current code and gaps

| Area | Inspect | What to change |
|---|---|---|
| Data and timing | src/StartLine.Application/Features/PersonalCoach/PersonalCoach.cs, src/StartLine.Infrastructure/PersonalCoach and src/StartLine.Domain/Coaching/PersonalCoachWeek.cs | Keep Sunday 21:00 runner-local review, Monday catch-up, durable claim and push. The worker reads Garmin directly. The MCP six-review snapshot does not feed the weekly advisor. Do not assume live configuration or complete samples. |
| Rules | src/StartLine.Domain/Coaching/PersonalCoach.cs and MarathonProgression.cs | Current progression uses two weeks, one optional +1 easy km, a fixed 4 km block or a five-minute goal improvement. It can exclude a whole week after acceptance, reject builds inside 28 days and miss multi-step sessions. Separate race outlook, eligibility and workout generation. |
| Provider | src/StartLine.Infrastructure/PersonalCoach/WeeklyAdvisor.cs and IWeeklyAdvisor | OpenAI currently receives two numeric reviews only after a candidate exists. BUILD, HOLD and RECOVER cannot design a week. Keep deterministic fallback. |
| Writes | src/StartLine.Domain/Plans/PrescriptionRevision.cs, PrivatePrescription.cs, SavedPlan.cs and application AnswerPersonalCoachSuggestionHandler | One change per week today. Preserve stable IDs and revision history. Add one atomic bundle, with explicit old and new goal, zones and all affected steps. |
| Owner tools | src/StartLine.Application/Features/PrivateCoachPilot/PrivateCoachPilot.cs and client/src/features/private-coach | Existing outlook, consent, proofs, manual previews and undo must agree with the weekly verdict. Keep MCP read/preview only. No second scheduler. |
| UI | client/src/features/personal-coach/PersonalCoachCard.tsx, client/src/features/runner-home/Home.tsx, client/src/lib/types.ts and api-schema.ts | Existing card accepts one summary. Add a short weekly diff, evidence and one decision for the complete bundle. Refresh Plan, Home, calendar and structured exports together. |

## Delivery sequence

### 1. Owned evidence and five assessments

- [ ] Build a versioned snapshot for the authenticated/configured runner and active private plan. Use up to six completed reviews plus matched session metrics, dated benchmarks and the upcoming plan. Show coverage, last successful sync and missing sources. Restrict prior reviews to this plan. Keep historical PBs and previous marathon mileage separate from recent load. A previous 34 km run months ago must not become the current baseline. Missing data is unknown. Deduplicate retries, moved workouts and multiple recordings. Count planned and extra running separately. No new Strava API calls.
- [ ] **Speed.** Compare prescribed versus actual work laps, completion, recoveries, repeat consistency and recent elapsed-time benchmarks. Exclude warm-ups and stops from interval splits. Distinguish a maximal benchmark from a controlled session. Use measured splits first, optional runner feedback for context and safety. Preserve explicit Garmin pace bands for every work step, including edited intervals, tempo, recovery and race pace.
- [ ] **Endurance.** Compute recent weekly km, longest completed run over 30 days, distance consistency, pace fade and HR drift on comparable segments, late marathon-pace adherence and post-run recovery. Separate flat steady running from hills, heat and stops when known. Do not infer drift from averages. Capture cramps, pain and next-day leg fatigue. Select long runs using the matrix below.
- [ ] **Recovery.** Compare sleep, HRV, resting HR and training load against the runner's own baseline with observation counts. Include soreness, illness, changed-stride pain, missed sessions and gym fatigue. Explain each hold, ease or progression. Pain or substantial fatigue overrides a fast result and any AI increase. Preserve existing ease paths even if the provider fails. Never stack missed sessions.
- [ ] **Nutrition.** Add optional post-run fields for duration, consumed carbohydrate grams, fluid ml, sodium mg, GI tolerance, heat and cramps. Capture pre/post body mass only with consent. Distinguish missing from zero. Compute tolerated g/h, ml/h and mg/h with correct units. Include drink carbs and distinguish sodium concentration from hourly intake. Suggest a rehearsable breakfast, timing, products by serving, totals and a tolerance-based next trial. No universal fluid or salt dose, no diagnosing cramps as sodium deficiency. Avoid aggressive restriction around key runs. Retain tested race-day choices. Keep sensitive free text and body measurements out of provider payloads.
- [ ] **Strength.** Read gym completions, upper/lower split, load, sets and leg soreness. Support moving or reducing future lower-body work around intervals, long runs, rehearsal and taper. Show the exact affected workout and volume delta. Respect locked moves and completed gym sessions. Existing EnsureOnlyFutureChanged protects all gym work. Add a narrowly scoped, owner-approved future-gym operation with tests, never relax the shared guard globally. Keep gym and run cards separate.

### 2. Plan feasibility and long-run selection

Evaluate the plan at import, after accepted changes and weekly. If there is no remaining qualifying benchmark or durability session before the assessment deadline, surface the gap and offer a feasible future test or explain why the outlook stays uncertain. Current rules require a designated trial of at least 10 km plus a 24 km LongRunRacePace with at least 30 planned work minutes and 90% at pace in the current/previous reviews. A 5 km benchmark and 22.5 km peak cannot satisfy that path. Check title-based trial detection and Race-zone filtering. Replace brittle title matching with explicit workout metadata and backwards-compatible mapping. Surface missing evidence rather than silently waiting.

Keep a saved race goal, estimated range, confidence, evidence dates and proposed test pace as distinct values. A faster short benchmark can justify a controlled test, not a marathon upgrade alone. Assess independent speed and endurance signals across multiple weeks. Run outlook updates during taper without scheduling catch-up mileage. A pace test must not rewrite the race goal. A separately approved goal change must update matching bands, structured steps and derived displays without changing unrelated trials. Support realistic holds and slower outlooks as well as improvement. Document and test thresholds, uncertainty and rounding.

| Format | Selection and structure |
|---|---|
| Easy endurance | Baseline, volume consolidation or insufficient quality evidence. All easy steps with explicit pace ranges. |
| Progression | Increase pace in measured late segments with a stated ceiling. Keep total distance stable when introducing intensity. |
| Marathon-pace blocks | Repeated measured race-pace segments with easy recoveries and warm-up/cool-down included in total km. Progress one variable at a time. |
| Fast finish | Continuous final segment at validated pace after easy kilometres. Require fatigue resistance and a fallback if form deteriorates. |
| Dress rehearsal | Select an appropriate pre-taper date, usually about three weeks out when feasible. Include kit, breakfast, fluids, fuel and pacing already tested. Preserve taper. |

The source video illustrates 26–32 km easy, 28 km progressive, 26 km with 3 × 5 km, a 30 km fast finish and a 32 km rehearsal. These are reference formats only. Scale to current evidence. Do not force them on consecutive weekends. Keep recovery weeks and account for the full weekly load including strength. Prevent excessive single-session jumps, simultaneous unearned volume and intensity increases, back-to-back hard days and stale progression after a poor recovery update.

### 3. Coordinated proposals and background AI

- [ ] Introduce a private engine interface behind an owner/plan feature flag. Keep legacy reviews readable. Use deterministic eligibility and a validated fallback planner. Replace the single change for this path with a versioned proposal containing plan/version, review window, evidence stamp, source, expiry, rationale, uncertainty, goal outlook and typed edits. Each edit identifies a session and before/after values. Weekly km must be recomputed from steps, including repeats, recoveries and time-based estimates. Do not double-count a long-run increase in the total. Never edit completed, logged, manually protected or current-day sessions.
- [ ] Allow a server-side OpenAI Responses API adapter to propose a complete structured candidate within allowed operations. Include eligible future slots, pace bands, remaining race horizon, numeric trend data, tolerances and constraints using ephemeral references. Exclude names, email, stable IDs, routes, raw traces, credentials, free text and synced Strava data including cached or derived Strava metrics. Maintain provenance through every feature. Verify provider permissions and consent before sending. Use strict JSON schema, no extra properties, store disabled, bounded cost/time/output and a fixed HTTPS endpoint. No model tools or direct writes. Confirm the selected model supports the schema. Do not confuse ChatGPT Plus or MCP login with server API access.
- [ ] Validate every candidate with the same domain code as fallback, including references, finite numbers, units, pace ordering, summed totals, taper, strength, recovery, protected dates and race constraints. Reject the entire invalid proposal. Test refusal, malformed response, unknown IDs, prompt-like text, timeout, 429, outage and consent revoked mid-flight. Label local fallback accurately. Record redacted outcome and reason codes only. Provider failure cannot remove the weekly review.
- [ ] Persist a pending proposal exactly once. Revalidate owner, active plan, consent, day, evidence, version and protected dates at read and accept. Invalidate superseded proposals on new pain, workout, plan edit, deletion or disconnect. Apply all edits in one transaction and one revision. Repeated accepts are idempotent. Decline retains every session. Undo restores eligible future values together, including previous goal, fuel and gym details. Never undo over a logged or newer overlapping session. Include schema migration, compatibility and rollback tests as needed.

### 4. Taperday experience

- [ ] Refresh after a completed run using available local evidence. Show provisional feedback with timestamps, then finalise one weekly proposal through the existing worker. A post-run update must not require the runner to open a chat. Respect mobile offline/stale states and send at most one privacy-safe notification per review. No training details on the lock screen.
- [ ] Home shows current target, potential range, confidence, what changed, why and an expandable old/new workout diff. Use **Accept changes** and **Keep current plan**. Retain an accessible history, undo where eligible, readable light/dark modes and simple watch-style steps. Show missing evidence or held recommendations when appropriate. Refresh across navigation and re-open. Never silently overwrite a workout already exported to a watch.
- [ ] Keep post-run capture quick. Existing answers remain optional. Ask only relevant follow-ups. Make fuel, cramps and leg fatigue available without requiring RPE to unlock timing analysis.

### 5. Validation and rollout

Use the [companion synthetic cases](private-coach-acceptance.json) as product acceptance examples. Convert them to domain, integration and Playwright tests against the actual pipeline. Add provider tests with a fake HTTP handler asserting the exact outgoing allowlist. Include two runners, changed plan, revoked consent, cross-runner access, public-plan isolation, duplicate worker, Sunday/Monday local boundaries, DST, decline, undo, failed save, double-click, stale tabs, migration from an old review, mobile and failed sync. Assert exports and calendar show exactly the approved step totals. Keep the original plan unchanged on every rejected case.

Start with tests/StartLine.Domain.Tests/Coaching/MarathonProgressionTests.cs, PersonalCoachTests.cs, tests/StartLine.Integration.Tests/PersonalCoach*Tests.cs, PrivateCoachPilotTests.cs, PersonalCoachCard.test.tsx and client/e2e/private-coach-pilot.spec.ts. Update dispatcher test registrations and generated API types. Follow docs/testing.md with disposable local SQL only. Run dotnet format StartLine.slnx --verify-no-changes, dotnet build StartLine.slnx -c Release, dotnet test StartLine.slnx -c Release --no-build and client npm run lint, npm run typecheck, npm test, npm run build and Playwright. Report actual pass/fail/skipped results with links. No automated tests against production.

Check private App Service configuration separately. Existing names are PersonalCoach__Enabled, PersonalCoach__RunnerId, PersonalCoach__GarminApiKey, PrivateCoachPilot__Enabled, PrivateCoachPilot__RunnerId, PrivateCoachPilot__GarminAssistantRunnerId, PersonalCoach__OpenAIModel and PersonalCoach__OpenAIKey. Match the owner IDs and enable consent in the app. Never commit values. Verify the Garmin reader, model request, persistence and push independently with synthetic staging data where available. Document missing credentials without claiming live coverage. Keep MCP optional. Provide a kill switch back to legacy local review with no pending unsafe writes.

Before marking ready, update the PR checklist with implementation commits, screenshots using synthetic data, migration notes, remaining limitations and rollout/rollback steps. Keep CI and staging smoke gates. Do not merge or deploy as part of this handover.
