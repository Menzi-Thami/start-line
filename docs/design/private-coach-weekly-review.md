# Required private pilot follow-up: weekly reviews led by recordings

Status: required implementation work, **not implemented** by `2190d3f`. The current bidirectional implementation is
feedback-led and can write midweek. Passing checks for that commit do not establish this newer requirement.
Keep PR #368 draft until the work and acceptance below are complete. This changes only the configured private pilot.

## Intended experience

Collect runs throughout the week. Review the completed training week on Sunday evening in the runner's configured
time zone and prepare the week starting Monday. Assess the wider training block as context, preserving its base,
build, cutback and taper. Routine progression is a weekly decision, not a reaction after every run.

Recordings should supply completion, measured work, pace, consistency and usable heart-rate trends. Optional feedback
adds information the watch cannot establish, particularly pain, illness, unusual fatigue and ambiguous recordings.
Routine success must not require ticking every run, rating it or answering whether every rep met its target.
A missing answer or missing import is unknown, not a failed run. No automatic check-in, RPE or target answer is created.

The weekly card should say what was observed, the confidence, Progress / Hold / Ease, what changes next week and why.
For example: repeated verified work completed consistently supports a small increase; repeated verified incomplete
work or fading performance can support an appropriate reduction. Keeping the written progression is also a decision.

## Implementation tasks for Claude

- [ ] Replace the anytime automatic writer with a runner-local weekly review window. Use Sunday 21:00 as the pilot
  default. An early review may apply only after the final planned run is accounted for, with sufficiently fresh sync
  and no unresolved imports. Otherwise show Waiting for run data and retry after the week closes, starting Monday
  00:15. The existing 15-minute worker can check for due reviews; it is not permission to write every 15 minutes.
- [ ] Identify the source Monday and target Monday explicitly. Key idempotency and the shared automatic budget by
  the **target training week**, not the wall-clock week in which the worker happens to run. Handle late startup and
  timezone changes without duplicate application. Keep a review receipt and its actual evidence period.
- [ ] Aggregate the completed week's evidence and use preceding comparable weeks for trends. Separate measured
  volume, workout execution, recovery signals and evidence coverage. Deduplicate uploads/synced copies and multiple
  devices; keep planned work separate from actual work. Travel/rest/cutback weeks are not poor adherence.
- [ ] Build a recording-evidence path independent of check-ins. Audit and ingest genuine structured-workout/manual
  lap markers where supported. Distinguish workout laps from automatic kilometre splits. The current
  `WorkoutExecution` aligns windows from recording start, and `SessionAssessment` deliberately treats repeated
  intervals as unverified. Those windows, whole-run pace and kilometre auto-laps cannot establish rep success/failure.
- [ ] Make work completion, consistency/fade and suitable heart-rate response the primary inputs where reliable.
  Compare equivalent work and current fitness, including rep length, recovery and total work; a harder written
  workout already supplies progression. HR alone cannot prove comfort, pain-free running or recovery. Missing HR
  is not failure. Short strides, easy recoveries, hills, heat, pauses and sensor/GPS faults need appropriate treatment.
- [ ] Make optional RPE/pain/illness feedback supplementary and an override when relevant. Ask a focused question
  only when necessary; otherwise explain a hold for uncertain evidence. Do not turn recorded metrics into fabricated
  owner-authored answers. Keep source confidence explicit and separate from any race-time prediction.
- [ ] Review the next training week as a unit. Apply independently justified workout changes in one atomic revision,
  retaining the plan, history, gym, travel, logged/current-day work and taper. Preserve the existing small pace steps,
  written bounds and independent progression/easing permissions. Do not increase pace, repetitions and mileage
  together. Existing written volume/progression remains the starting point.
- [ ] Apply the same weekly gate to unattended MCP training changes, so an assistant cannot bypass it. Explicit
  owner-reviewed changes and owner-stated availability remain separate operations. Keep exact previews, stale-input
  rejection, concurrency, undo and evidence-consumption protections. Account for legacy automatic revisions during
  rollout rather than granting an extra change because the receipt scheme changed.
- [ ] Treat late/corrected/deleted recordings and consent revocation explicitly. Refresh pending assessments safely;
  do not rewrite past reviews or repeatedly alter a target week after its automatic revision. Preserve ownership and
  activity-source expiry boundaries. A failed save/retry must not produce a second revision.
- [ ] Update Plan, generated API types, exports, operating documentation and the handover. Show next review timing,
  reviewed dates, data coverage and the next week's actual changes. One-time opt-in must suffice for ordinary reviews.

## Recorded-data source boundary to resolve

Own uploaded FIT/TCX recordings are available to the durable coaching path, but genuine workout laps are not currently
retained. Strava sync is available as a rolling cache. Under the existing contract in
[docs/strava-sync.md](../strava-sync.md), durable coaching calls/derived plan changes use check-ins and uploads only,
and cached Strava data is excluded from MCP context. A new permission checkbox does not resolve those constraints.

- [ ] Establish a supported automated recording source for this pilot. Verify any required provider permission or
  implement a supported direct/first-party file-ingestion route. Record what actually supplies workout laps and HR.
  Do not claim that Garmin coaching access is available or required; it is not the same as access to recordings.
- [ ] Until that source is established, keep synced Strava observations transient and source-labelled; do not persist
  derived prescriptions/summaries or disclose cached data through MCP contrary to the existing contract. This is an
  explicit delivery gap, not a reason to quietly fall back to mandatory questionnaires and call the requirement done.

## Required synthetic acceptance matrix

| Sequence | Required result |
| --- | --- |
| Runs arrive Tuesday/Thursday, no RPE or target answers | Evidence accumulates; no routine midweek revision. |
| Complete comparable recorded week, Sunday evening | One justified next-week revision or an explained hold; reliable recordings do not need manual success answers. |
| Sunday workout/import still pending | Wait for data; no invented skip, miss or automatic reduction. Catch up after closure. |
| Runner-local Sunday/Monday boundary, UTC and DST cases | Correct source/target Mondays; one target-week receipt across early/late execution and restart. |
| Repeated verified successes, misses and mixed results | Data-led progress/ease/hold respectively, preserving written progression and workout intent. |
| Unlapped intervals, kilometre auto-laps, pauses and noisy short strides | Uncertainty is explicit; inferred windows cannot manufacture rep misses or successes. |
| Uploaded/synced duplicate, multiple devices, expired/deleted source, missing HR | No double counting or fabricated failure; retention and consent boundaries remain valid. |
| Travel, cutback, taper, current/logged sessions and illness/pain feedback | Protect the prescribed structure and recovery; use relevant feedback without requiring routine questionnaires. |
| Two processes, uncertain save, retry, late correction, revocation, account switch | At most one atomic target-week revision; no stale overwrite or cross-account evidence. |
| Next-week Plan -> calendar -> decoded FIT -> reload -> undo | Same adjusted targets and preserved history across all outputs. |

Use disposable local SQL and synthetic recordings, including real lap fixtures through the parser/API path. Add domain,
API/persistence and browser sequence coverage; run the full checks for the implemented head. Local/emulated tests still
do not establish actual provider onboarding, physical iPhone behavior, staging acceptance or forecast accuracy.
