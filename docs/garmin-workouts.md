# Workouts on a watch: compact card, .FIT export, Garmin Training API (prepared, off)

Spec: [implementation/garmin-workout-sync-and-prescription-ux.md](implementation/garmin-workout-sync-and-prescription-ux.md).
Visual reference: [implementation/garmin-workout-prescription-reference.svg](implementation/garmin-workout-prescription-reference.svg).

## What a runner sees

- **One compact workout card** (`client/src/features/plan/WorkoutCard.tsx`, model in `workout-model.ts`) on the day page,
  the day preview, the plan's week list and the private-plan import preview. It shows the title once, the total (with `~`
  and "Estimated distance" when timed stages make it an estimate), the **work pace** named for its zone ("Tempo pace /km",
  never the whole run's pace), a thin profile (bar widths from time; "Stages in order, not to scale" when a stage has no
  time or pace), each stage once (a repeat shows its block once with "× n"), one short cue, and the plan's own words
  behind "Workout notes" so nothing is lost or said twice. Theme tokens only, so Frame and Night Run both carry it.
- A plain run (one stage) has no chart or stage list: distance, its pace and its own description.
- A plan saved before steps existed shows its distance, the zone's pace and its words. Intervals are never guessed from text.
- **Upcoming run:** the card is open on the day page. **Finished run:** the recorded run leads (unchanged) and the plan sits
  collapsed under "Review planned workout". Opening, downloading or anything else on the card never marks a run done.
- **Download workout (.FIT)** appears only on an upcoming or today's run of the runner's own saved plan that has steps and
  isn't logged yet. Never on shared/anonymous plans, past or finished runs, rest or strength days. The older experimental
  .tcx export in the plan's tools row is unchanged.

## .FIT export (works without any Garmin access)

- `StructuredWorkout.From(PlannedSession)` (`Domain/Plans/StructuredWorkout.cs`) is the single mapping from the plan's
  steps to a watch workout: ordered stages, repeats with their count, time (s) / distance (m) / open (lap) durations,
  warm-up / active / interval / recovery / cool-down, and pace bands as speed in m/s (low = 1000 / slowest s per km,
  high = 1000 / fastest). Stored distances are kept exactly (3,576 m stays 3,576 m); rounding is display-only.
- It refuses, with a reason the runner can act on, strength/rest days, runs saved without steps, nested repeats, repeats
  outside 1–99, impossible paces (outside 2:00–20:00 /km or reversed), non-finite or non-positive amounts, and runs that
  would need more than 50 file steps. Nothing is coerced. Every generated run of every distance converts (tested).
- `GET /api/v1/me/plans/{id}/sessions/{date}/{type}/workout.fit` (`MyWorkoutsController`, `GetWorkoutFileQuery`): runner
  sign-in required, the plan must be the caller's (someone else's is 404), and the run is rebuilt on the server through
  `PlanBuilder.BuildPlan` with the coach's calls, moves, replans and a private prescription's exact steps, exactly as
  opening the plan does. Nothing the client sends shapes the file. `application/vnd.ant.fit`, `no-store`, file name
  `taperday-YYYY-MM-DD-type.fit`.
- `FitWorkoutFileWriter` (`Infrastructure/Workouts`) encodes with Garmin's FIT SDK (already used for uploads), server-side
  only as its licence asks: FileId type Workout, a Workout message (running), WorkoutStep messages; a repeat is a
  `RepeatUntilStepsCmplt` step pointing back to its block's first step. Tests decode the bytes again, check the CRC, and
  compare every step, index, repeat count and speed band.

**Not verified:** that a Vivoactive 6 (or any watch) imports the file over USB. No hardware was available. The app says
so in its "How to put it on a watch" help and makes no Bluetooth or Garmin Connect claim. A Garmin Connect *activity*
upload is not a workout import.

## Garmin Training API: prepared, switched off

- Seam: `IGarminTrainingProvider` (`Application/Features/Workouts/GarminTraining.cs`) with `Availability` and
  `PublishAsync(runnerId, StructuredWorkout)`. The only implementation, `GarminTrainingProvider`, always reports
  `Live = false` with a plain reason and throws if asked to publish. Nothing pretends a workout was sent.
- Setting: `Garmin:TrainingApi:Enabled` (App Service `Garmin__TrainingApi__Enabled`), default `false`. Turning it on does
  not make sending live; it only changes the reason text, because no adapter exists yet.
- `GET /api/v1/me/workout-delivery` reports `{ fileDownload: true, garminLive: false, garminReason }`. The client shows no
  "Send to Garmin" button or Account integration until it is live.

### Why it is off (blockers, as of 2 December 2026)

1. No approved Garmin Connect Developer Program access for Taperday, so no credentials and no Training API documentation
   (endpoints, OAuth scopes, payloads, schedule/update/delete coverage, limits). Building from guesses is not allowed.
2. The account owner must confirm the programme terms, capacity, fees, regional/device availability, data licensing,
   privacy/consent, branding and retention rules before anything is enabled.
3. Not built until then: OAuth connect/disconnect, encrypted token storage, the per-session sync table (stable session id,
   content hash, desired date, external ids, status), the rolling 7-day reconciler/outbox with retries, Account →
   Integrations UI, and the "Send to Garmin" button. The existing Strava sync, its token encryption and `SyncJob` retries
   are the pattern to follow once documentation is in hand.

## Tests

- Domain: `StructuredWorkoutTests` (fixture conversion and exact speeds, open recovery, every generated run converts,
  refusals).
- Integration: `WorkoutFileTests` (FIT round-trip with CRC, owner download from a saved plan matches the plan's steps,
  another runner 404, signed out 401, strength 400 with reason, unknown date 404, Garmin reported off).
- Client: `WorkoutCard.test.tsx` (fixture rows and metrics, miles, plain run, legacy plan, hills without pace, strides,
  run/walk, profile scale), `DaySummary.test.tsx` (download only where eligible, finished run collapsed, no completion side
  effects), `e2e/workout-card.spec.ts` (phone 320/375/390/430 and desktop 1280 in light and dark, keyboard notes, no
  horizontal overflow, WCAG audit, miles). Screenshots: `docs/qa/2026-12-02/workout-card/`.
