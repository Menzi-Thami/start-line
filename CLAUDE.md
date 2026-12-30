# Taperday

## Sign-in and testing without the owner

Since 27 November 2026 every runner signs in with email and password ([docs/password-sign-in.md](docs/password-sign-in.md)).
To check sign-in or a runner journey on taperday.run, follow [docs/qa/test-accounts.md](docs/qa/test-accounts.md): what
you can do alone, the standing test accounts, `scripts/entra-test-accounts.mjs`, and the few steps that need the owner.
Never use a real runner's account. Older release history: [completion handover](docs/qa/2026-11-24/master-regression-acceptance.md#current-completion-handover-26-november-2026).

## Post-run rating and adaptive training (PR #295)

The free-form coaching chat retired in PR #295 stays retired. Standard weekly decisions remain rules-based.
Home reads a preview on Sundays and Mondays. Acceptance still requires the reviewed token. Goal suggestions
open Plan for a separate decision. The optional focus button can ask Gemini to select one approved tip.
Configure StandardCoach__GeminiKey as a server secret with a provider quota. Without it the local tip wins.
Only workload bands, interruption flags and approved options go to this provider after a tap. Never pass
raw recordings, names, IDs, notes, tokens or private credentials. A provider failure cannot block a review.
Until that key is set, tips are Taperday's own and nothing is sent. The privacy notice (version 2026-12-27) describes exactly
this use: change it, and its version, before sending the provider anything else.
The weekly call can also step up distance or the long run (one thing a week, after three strong weeks; a planned lighter week
doesn't break the row), choose between five long-run formats, and restart the distance after two short weeks. All of it lives in
nullable fields on `CoachDecision`, so older calls rebuild the same plan. A faster goal needs a timed result, and for a marathon
long runs that hold up. A runner with no uploads gets there by logging a timed 5 or 10 km as an extra run.
Home also offers a new goal, faster or slower (`GoalOffer`, `GET/POST /me/plans/{id}/goal`): only on the coach's own calls,
previewed first, and applied in place so check-ins, race and running days stay. Runners rate a run in two taps
([docs/post-run-rating.md](docs/post-run-rating.md)); only their own answers are stored, and the rules-only coach uses them.
The owner has since requested a separate, single-owner private coaching pilot: bounded plan changes, an evidence-based
race outlook and opt-in external MCP tools. It is off by default and does not restore chat. Its only provider call is the
owner-consented weekly planner described in docs/personal-coach.md, never for other runners. See
[docs/private-coach-pilot.md](docs/private-coach-pilot.md), which supersedes the retired MCP brief for this pilot only.
The private owner app now computes its outlook from available Strava recordings and own effort feedback, without
copying synced measurements into manual benchmarks or disclosing them through MCP. Source classifications are
owner judgement only; imported snapshots expire with their sources and all training changes still need acceptance.
Specification and acceptance matrix: [docs/claude-pr295-execution-contract.md](docs/claude-pr295-execution-contract.md).
Releasing to production (`main`) needs the owner's explicit approval.

Product name **Taperday** (domain taperday.run). Code and project names stay `StartLine.*` on purpose.

A free running-plan builder. Pick a race (from the catalogue or any distance and date), a goal time,
the days you can run and your long-run day, and get a week-by-week plan with pace zones. No account
needed: the API is stateless and the same inputs always produce the same plan, so a plan is shared as a link.

Distances: 5K, 10K, half, marathon, ultra (≤ 60 km, e.g. Two Oceans) and long ultra (> 60 km, e.g. Comrades).
Each trains differently: see `src/StartLine.Domain/Plans/TrainingPlanGenerator.cs` (`Rotation`) and `WorkoutBuilder.cs`.

## Stack
- **Backend** (`src/`): .NET 10, Clean Architecture (`Domain → Application → Infrastructure → API`), own
  CQRS dispatcher (`Application/Common/Dispatcher`, **not MediatR**), FluentValidation in a pipeline
  behaviour, typed exceptions → ProblemDetails, API versioning (`/api/v1`), OpenAPI + Scalar (dev),
  rate limiting (per IP), health checks, OpenTelemetry (OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, otherwise Application Insights when `APPLICATIONINSIGHTS_CONNECTION_STRING` is set).
- **Accounts**: EF Core on SQL Server, Microsoft Entra External ID with email one-time codes. Anonymous plan generation remains stateless; local accounts stay off until configured.
- **Race calendar** syncs itself: every `IRaceSource` is fetched at startup and every `RaceCalendar:SyncInterval`,
  reconciled by `RaceReconciler` (highest priority wins; organiser or agreeing sources = confirmed date) and published
  to the in-memory store. The curated list in `appsettings.json` is just the lowest-priority source. To add a source,
  implement `IRaceSource` in `Infrastructure/Races` and register it in `AddInfrastructure`. Check the site's terms first.
- **Frontend** (`client/`): React + Vite + TypeScript.
- **Tests**: xUnit + Shouldly + NSubstitute + `FakeTimeProvider`; ArchUnitNET layer rules; integration
  tests through `WebApplicationFactory` with a pinned clock.

## Safe testing

Read [docs/testing.md](docs/testing.md) before running tests. **Automated suites must never target production or real runner data.** SQL integration tests migrate and reset their database; use disposable local SQL/LocalDB only. The test factory rejects remote hosts and non-test database names. The owner's separate controlled-production-test authorisation covers only the live checks and dedicated test identities described in the current handover; it does not permit automated SQL tests or QA on real runners. Plan/run changes also require multi-step sequence tests across editing, failed saves, reloads and source availability; record the coverage matrix and gaps, not just a green count. Run the full checks before merging and report limitations honestly.

## Commands (repo root)
```bash
dotnet build StartLine.slnx        # must be 0 warnings (TreatWarningsAsErrors)
dotnet test  StartLine.slnx        # Domain, Application, Architecture, Integration
dotnet run --project src/StartLine.API --launch-profile http   # http://localhost:5122, Scalar at /scalar
scripts/check.sh                   # every check, before any merge (backend, client, end-to-end)
```
`UseAppHost=false` is set because locked-down Windows devices block the generated .exe.

**Before merging any PR, run `scripts/check.sh` locally and merge only when it passes.** CI also runs on pull requests,
with backend/frontend checks, Chromium journeys and the additional browser-engine connection suite. Shipping follows
[docs/how-we-ship.md](docs/how-we-ship.md): pushes to staging deploy staging; production requires the explicit release workflow.

## Layout
- `Domain/Running` — `Distance`, `Pace`, `RaceTimePredictor` (Riegel), `TrainingPaces` (zones from goal).
- `Domain/Activities` — an uploaded run: `Track` (moving time, interpolation), `Splits`, `Halves`, `BestEfforts`,
  `PlannedSessionMatch`. Read from Garmin .fit by `Infrastructure/Activities`; see `docs/activity-import.md`.
  Synced from Strava as a 7-day rolling cache (`ActivityOrigin`, `StravaCache`); see `docs/strava-sync.md`. Nothing kept
  for good is worked out from a synced run: the coach's calls use check-ins and uploads only (`CoachEvidence`), Home's totals
  retain ticked sessions and uploads (`RunningLog.Of`). Home's current view (`RunningLog.WithSynced`, `includeSynced=true`)
  counts valid Strava measurements automatically without writing them into saved history; source contributions and expiry
  remain explicit. See `docs/automatic-running-totals.md`. A held Strava run that matches a planned running session shows
  it completed "via Strava" (`SyncedCompletions`, `GET /me/plans/{id}/strava-completions`): computed on every read, never
  stored, gone when the cached copy lapses or Strava is disconnected; the runner's own tick or skip always wins, a skip
  with a matching run shows as a conflict, and "Keep this tick" saves the runner's own Done. Never on strength, rest or
  race days, ambiguous days or trivial runs; time-based sessions are judged by duration. Coaching calls ignore it.
- `Domain/Sync` — `ProviderConnection` (encrypted tokens), `SyncJob` (retries), `RateLimit`. Worked by
  `Application/Features/Sync/StravaSyncRunner` behind `IStravaApi`; tests use `FakeStravaApi`, never Strava.
- `Domain/Plans/SavedPlan` — a runner has **one current plan** (a filtered unique index enforces it). A new plan for the
  same race updates it in place; another race replaces it (the old one is kept server-side as `Archived`; past plans are
  browsable read-only in Journey → Training chapters, even without a current plan). History is paged, with no lifetime plan-count limit. Signed-in runners open on Home; removing a plan with check-ins archives it to retain running history. See `docs/plan-history.md`.
- `Domain/Plans` — `TrainingPlanGenerator` (phases, volume, taper), `WeekLayout` (which run goes on which
  chosen day), `WorkoutBuilder` (concrete sessions per distance), `PlanProfile` (per-distance shape).
- `Application/Features/{Plans,Races,Predictions}` — query + validator + handler per feature.
- `Infrastructure/Races` — race sources, the in-memory store and `RaceSyncWorker` (timer on `TimeProvider`).
- `API/Controllers` — thin: bind → dispatch → return.

## Conventions
The proposed Home and run-detail refinement has one [simplicity implementation plan](docs/design/taperday-simplicity-plan.md).
Read it before that work and update its checklist/evidence; it is a planning brief, not a claim that the redesign is implemented.

Read `.claude/rules/engineering-principles.md`. In short: inject `TimeProvider` (no `DateTime.Now` in
logic), inward-only layer deps, plain-C# domain, typed exceptions (never catch-and-return-null), one
branch per concern, merge `main` into feature branches. Commits: `feat(scope): …`.
**Never** add `Co-Authored-By` or any AI attribution to commits, PRs or code.

Training rules worth knowing before changing the generator: weekly volume grows ≤ 10%, every 4th
week is a cutback, hard days are never back to back when the chosen days allow it, long runs are capped by
distance *and* time, and race week is light with one sharpener and a shakeout. Each rule has a test.

**Past sessions never change.** A plan is rebuilt from its answers, so anything that changes them (a goal, days, a replan)
first calls `PlanHistory.RememberAsync`, which stores the days gone by as they were asked for, with their paces, in
`SavedPlan.Past` (`PastTraining`); `PlanBuilder` lays them back over every rebuild. Show a session's own `targetPace` when it
has one, never its zone's pace in `plan.paces`. Edits also send back the plan's `answers` stamp, so one made from an old copy
is refused rather than undoing a newer one.

"Replan from here" (`PlanReplan`, `TrainingPlanGenerator.Replan.cs`) keeps the weeks already run and rebuilds the
rest from a share of what the runner had built (missed 80%, ill 60%, injured 50%, behind: last week's km), with the
same rules plus easy-only return weeks (ill 1, injured 2). Rebuilt weeks keep their phase, restart the cutback count
and are held to the 10% limit on their real (rounded) distance. A plan keeps one replan; the latest wins.

Plans carry a generator version (`PlanParameters.GeneratorVersion`, `v=` in the link, `GeneratePlanQuery.Version`, a
`GeneratorVersion` column on saved plans), so a plan keeps the shape it was built with. No version means 1: every plan
made before per-distance shapes. **Version 1 must never change**; `GeneratorV1SnapshotTests` hashes a set of v1 plans.
Version 2 (`PlanShape`, `TrainingPlanGenerator.Shapes.cs`): front-loaded volume growth, 5K/10K volume
levelling off about three-fifths through the build, a stepped long-run track for half, marathon and ultra, a cutback
every 3rd week for new runners, and the 10% limit held on each week's real distance. Version 3 (`SizedVersion`) sizes hard
sessions to the week and gives halves and marathons a long-run floor.
Version 4 (`RacePaceLongRunsVersion`, `TrainingPlanGenerator.RacePaceLongRuns.cs`) gives a marathon's long runs
race-pace blocks sized to the runner; every other distance is the same as version 3. The rule, the ladders and the
reasons are in [docs/race-pace-long-runs.md](docs/race-pace-long-runs.md).
**New plans are version 5** (`LevelsVersion`, `TrainingPlanGenerator.Levels.cs`): the runner chooses Easy, Medium or Hard, and can
change it later after seeing the new weeks. The lengths, the limits and the reasons are in
[docs/training-levels.md](docs/training-levels.md).
Every generator rule test runs for every version (the `…V2Tests`, `…V3Tests`, `…V4Tests` and `…V5Tests` subclasses), and versions 2 to 5
are frozen byte for byte by `GeneratorFrozenSnapshotTests`. A shape change after this needs version 6, never an edit to an
older one. A rule checks the constant of the version that brought it (`SizedVersion`), never `LatestVersion`, which moves.
A runner on version 1 to 3 is offered version 4 in their weekly review, and only where it changes their training. Version 5 is never
offered that way: it needs a level, which only the runner can choose.

Run types (easy, tempo, intervals…) and race evidence come from the recording, never from a label: `RunDetection`, worked out
on read and never stored. Rules and limits: [docs/run-detection.md](docs/run-detection.md).

The goal outlook (`GoalOutlook`, `TrainingPlanGenerator.AssessGoal` in `TrainingPlanGenerator.Outlook.cs`) is the coach's
read on whether the goal is realistic and why: a verdict (`NotAssessed`, `AheadOfGoal`, `OnTrack`, `Stretch`, `AtRisk`), a
sentence, reasons in plain words, and a suggested goal when ahead of it or at risk. It is a pure function of the plan, so
it lives *outside* `TrainingPlan` and can never change a generated plan or a v1 hash (adding even a null property to
`TrainingPlan` would change every snapshot hash); `PlanBuilder` calls it and the DTO carries it. **One plan never gives two
verdicts on the same goal**, so it defers to what already judges one and only adds a read where nothing has: a rebuild's
`SuggestedGoal` slower than the goal is `AtRisk` with that very goal; the coach's `SuggestedGoal` faster than the goal
(three strong weeks) is `AheadOfGoal` with that very goal, and recorded runs never say it sooner; a fresh plan's
`low-volume` warning (decided by the plan's own `PlanShape`) caps the build at `Stretch`, and the outlook never re-derives
reachable volume itself. Otherwise it reads the runner's fitness against the goal, by the same `Fitness` and Riegel as the
coach: the coach's estimate from recorded runs, or a `RecentResult` the runner gave (kept in the link, request and saved
plan). A full build can take a share of the race time off by experience (8%, 5%, 3%), scaled by the
weeks of building left and the share of the original peak a rebuilt plan keeps; a goal asking up to half of that is
`OnTrack`, up to all of it `Stretch`, more `AtRisk`. Beyond the marathon only the build is judged. Every threshold is a
named constant with a test (`GoalOutlookTests`).

How big an ask a goal is (`GoalFeasibility`, `GoalCheck.Classify`) is one scale, used by the outlook, the wizard's check
(`POST /plans/goal`, stateless, always the same answer the plan would give) and the goals offered after a race
(`NextChapterGoals`, `GET /me/journey/next-goals`). It never blocks a goal and never changes a session. Ranges for easier
and harder weeks (`WeeklyMileage`: 3%, 5%, 8%, 10% up; 10% down) are candidate values to check against real training.
Next goals never read a time taken from a synced Strava run.

A runner can choose the day their plan starts (`PlanParameters.StartOn`, `start=` in the link, `GeneratePlanQuery.StartOn`,
a `StartOn` column on saved plans), from the day it's built to two weeks before the race. Weeks still run Monday to
Sunday, so a start mid-week makes a short first week holding only the runs from that day. Without it a plan starts the next
Monday, exactly as before, so no plan changes and no generator version is needed.

Run/walk (`RunWalkMode` Auto/On/Off: `PlanParameters.RunWalk`, `rw=on|off` in the link, `GeneratePlanQuery.RunWalk`, a
`RunWalk` column on saved plans, null for Auto) puts Galloway-style walk breaks on the long runs, the ultra medium-long run
and race day of plans from version 3 (`RunWalkRules`, `PlannedSession.RunWalk`, the run/walk chip on the plan). Auto is on for a
marathon of 5 h 30 min or slower and an ultra of 10 hours or more; the ratio comes from the long-run pace. Distances, easy
runs and hard sessions never change, and versions 1 and 2 ignore it.

Every run carries its `Steps` (`SessionSteps`, built in `WorkoutBuilder` from the same numbers as its `Detail`): warm-up,
the work with its recoveries (a `Repeat` holds its block and count), cool-down. Every running step has a distance or a
time and that week's pace range, so a runner with a watch has numbers to hold: fartlek and hills at interval pace (hills
say the pace drops on a climb), strides and fast bursts at its quick end, every jog timed at recovery pace. Only the walk
between strides has no pace. Hills, fartlek and strides keep how they should feel as well. They're guidance about the
same sessions, not a change to
them, so every plan of every version has them and `GeneratorV1SnapshotTests` leaves `PlannedSession.Steps` out of its
hash. A new kind of session needs its steps and a case in `SessionStepsTests`.
The plan shows a session through one compact `WorkoutCard` (total, work pace, profile, each stage once, notes), and an
upcoming run of a saved plan downloads as a .FIT workout built on the server from those same steps (`StructuredWorkout`,
`FitWorkoutFileWriter`). Garmin's Training API is only a switched-off seam until Taperday is approved: see
[docs/garmin-workouts.md](docs/garmin-workouts.md).

Taperday installs as an app (a PWA): `client/public/manifest.webmanifest`, the icons beside it, and `client/public/sw.js`,
registered only in a production build (`lib/install-app.ts`, as `sw.js?api=<API origin>`). The worker keeps **only the
app's own files**: the page network-first (so a deploy always shows; the last copy only offline) and the hashed
`/assets/*` cache-first. It never caches another host, so the API, sign-in and anyone's data are never stored by it; keep
it that way. Its one request elsewhere is a notification's "Tick it", which posts that push's key to the API it was
registered with (https only). Bump its `VERSION` to
drop an old cache. `sw.js` and the manifest are served `no-cache` (`staticwebapp.config.json`). The Add to home screen option
is a section in Account, under Notifications (`features/install`).

A plan's own calendar feed (`GET /api/v1/plans/calendar.ics?{inputs}`) is that plan as built, forever. A signed-in runner's
own plan subscribes instead to their personal feed, `GET /api/v1/calendar/{token}.ics` (`Features/Calendar`): anonymous, as
calendar apps can't sign in, keyed by `Runner.CalendarToken` (made by `GET /me/calendar`, replaced by `POST /me/calendar/reset`),
and it serves whatever plan is current, built through `PlanCoach` as opening it would, so changes, coach's calls and replans
all reach the calendar. The token is a secret: never exported or logged, and redacted from traces (`SecretPaths`).

Reminders are opt-in Web Push (`Domain/Notifications`, `Application/Features/Notifications`, `Infrastructure/Push`), per
device, turned on in Account. `Reminders.DueDay` decides when from the plan as written and the runner's own clock: the day's run at their time
(distance, pace, the plan's words), race day, and on a Monday a new week if they asked (last week's check-ins, this week,
today). What comes from runs (the coach's call, made via `PlanCoach` as opening the plan would, coached numbers, distance
run) is added only with `Push:IncludeRunData`, off by default, so no Strava data is pushed unless that's turned on. A day's reminder is marked sent before it's sent (with a rowversion), so it goes once at most; one missed while
the app slept goes out later that day. `ReminderWorker` sleeps until the next one is due and is woken by
`ReminderScheduleInterceptor` when a plan, time zone or device changes: it never polls the database. Daily guidance is a per-device choice (06:00 by default for new devices; existing choices stay unchanged). Recent synced runs send one congratulations notification through `RunCelebrator`, opening the actual run without completing prescribed training. The atomic marker is on the cached activity and disappears with it. Old signed Tick it actions remain compatible. Read `docs/pwa-reminders.md` for device and hosting requirements. Push endpoints are
secrets: encrypted like Strava tokens, never logged, redacted in traces (`PushTraces`), and only push-service hosts are
accepted. VAPID keys come from App Service settings (`docs/deploy.md`); without them reminders stay hidden.

Running journey (`Domain/Journey`, `Features/Journey`, `/me/journey`, client `features/journey`): training complete is
not race complete. Achievements (`TrainingComplete`, `RaceFinished`) are evaluated on read from durable evidence only
(the runner's own Done; uploads and own distances for recorded km; never Strava or a date) and kept idempotently, once
per plan. Race results come only from the runner and can now exist without a plan. Journey includes race history and a
personal trophy cabinet; ambiguous legacy duplicates earn no cabinet trophies until reviewed. Event distance, actual distance,
official chip time and recording elapsed time stay distinct. The featured-race flag is not official Majors classification.
See `docs/journey-and-trophy-cabinet.md`. Recovery (`RecoveryGenerator` v1, versioned, never touches training
plans) is optional, readiness-gated by check-ins, red flags stop all exercise; maintenance is easy and optional. The
calendar shows Rest only inside a plan and recovery only on the recovery plan's own days. See
`docs/features/finish-line-api-contract.md`.

Adaptive training is explicit preview/apply: see `docs/flexible-training-week.md`. Existing v1/v2 generator outputs remain unchanged.

Personal coach (`Domain/Coaching/PersonalCoach.cs`, `Features/PersonalCoach`, `Infrastructure/PersonalCoach`): one
runner's own weekly coach for their private prescription, from their own Garmin data, off unless App Service settings
switch it on for one runner ID. Rules decide; at most one small change a week, made in place on future sessions
only (`PrescriptionRevision`, `SavedPlan.ReviseByCoach`). With `PersonalCoach__WeeklyPlans` on, the week is instead one
coordinated recommendation (`WeeklyPlanner`, `WeeklyProposalRules`), accepted or undone as a whole; an optional,
owner-consented provider may design it but is checked by the same rules (see docs/personal-coach.md). For the configured private pilot owner, this Garmin review
is advisory and the opt-in pilot presents suggestions only. Every change to paces, sessions or distance requires the
owner's explicit acceptance; neither assistant access nor historical automatic consent permits plan writes. See
[docs/personal-coach.md](docs/personal-coach.md) and [docs/private-coach-pilot.md](docs/private-coach-pilot.md).

## Tempo and interval assessment follow-up

The owner reported that sustained repeated quality work lost useful pace comparisons in the easy-run scoring fix.
[The dedicated Claude handover](docs/handovers/tempo-interval-pace-assessment.md) records the confirmed cause,
qualified-comparison requirements and acceptance matrix. This branch currently contains the handover only; the
runtime correction is pending. Continue its draft PR and preserve the easy/stride/recovery safeguards.
