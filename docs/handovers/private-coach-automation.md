# Private coaching automation handover

The owner's required outcome is bidirectional adaptation: progress workouts that repeatedly land comfortably on target,
hold appropriate training, and ease genuinely missed targets or fatigue. This supersedes the earlier easing-only pilot
scope and its Garmin dependency. Follow [the current contract](../private-coach-pilot.md), [AGENTS.md](../../AGENTS.md)
and [how-we-ship.md](../how-we-ship.md). The feature stays private to one configured owner and disabled by default.

## Required before staging: weekly review led by recorded data

The owner has refined the requirement: collect training data through the week, review on Sunday evening/after the
training week, and adjust the next Monday week or training block using recordings as the primary evidence. Optional
feedback should supply missing context, not be a mandatory questionnaire for normal progression.

**This is not implemented by `2190d3f`.** That implementation can apply midweek and requires RPE/target confirmation
for progression. Follow [the concrete implementation tasks and acceptance matrix](../design/private-coach-weekly-review.md).
The tasks include weekly scheduling/receipts, verified lap ingestion, a supported automated recording source,
recording-led decisions without fabricated check-ins, next-week atomic updates, UI and regression sequences.
Keep PR #368 draft and complete that work before the staging rollout below. The recorded green checks cover the
existing implementation; they do not establish this follow-up. Do not describe the pilot as fully data-led yet.

## Implemented at `2190d3f`

- An independent startup/15-minute worker evaluates owner-authored RPE and explicit work-target confirmation. It does
  not require Garmin coaching, a model key or an open Claude/Codex conversation. MCP connects an assistant; the worker
  provides unattended execution.
- Two comparable comfortable successes over 21 days can progress the next eligible quality work pace by 3 seconds/km.
  Reps, measured distances/durations, recovery and warm-up/cool-down stay fixed. Two work-target misses over seven days
  can ease work pace while keeping quality. Repeated excessive RPE can trigger recovery-oriented easing.
- Missing/mixed evidence holds training. Easy runs, strides, hills, unverified GPS windows and provider cache do not
  prove interval success. Existing written progression/recovery, pain, cutbacks, return-volume jumps, taper and logged
  days prevent inappropriate extra increases. Bounds and consumed evidence prevent ratcheting or replay.
- `AutoProgress` is a separate default-off opt-in. Existing easing or assistant access cannot authorise harder training.
  Background increases/decreases work without assistant access. MCP intensity writes require assistant-write permission,
  current evidence, an exact unexpired preview and progression consent for increases. There is one shared automatic
  revision per owner-local week. Global zone calibration remains owner-reviewed; goals/race pace do not change.
- MCP still has four tools: context, preview, apply and stated travel availability. Preview now accepts `ProgressSession`
  and `EaseIntensity` as well as the earlier operations. No consent, benchmark-authoring, arbitrary replacement or undo
  tool exists. Provider data and credentials remain excluded from assistant context.
- Plan explains Progress / Hold / Ease separately from the race-time outlook. Private quality feedback adds Yes / Not all /
  Not sure for work targets. The own answer survives offline edits/retries/reload/export. Recoveries are not pace graded.
- The active pilot refreshes after feedback, on app return and once a minute while visible. Background plan changes
  reach the displayed prescription. Reads are invalidated by newer writes and scoped to the verified account/plan.
- Travel retains the existing plan, benchmarks, gym, logs and outside dates, with no catch-up mileage. Reasons and
  assistant attribution remain inspectable and eligible owner Restore/Undo remains available.

## Migration and validation

The additive migration adds nullable `SessionCheckIns.TargetsMet`. Existing rows remain unknown. Consent changes use
existing JSON and missing `AutoProgress` deserializes false. The client schema is regenerated from the real API.

The PR records exact-head full-suite/CI results. Synthetic domain/API/browser sequences cover both directions, hold,
permission separation/revocation, stale confirmations, evidence consumption, weekly limits, failure/retry, export,
calendar/FIT parity, undo, offline correction, account changes and background-response races. Local/emulated tests do
not establish live external OAuth, physical iPhone behavior or forecast accuracy.

## Remaining live rollout checks

1. Merge/deploy to staging through the normal process and enable only a synthetic private-plan owner. Apply the new
   migration before running the new API. Leave the real owner and production untouched until acceptance.
2. With Garmin coaching disabled, exercise repeated successes -> progress -> retry -> fresh misses -> ease -> reload ->
   undo. Confirm unknown results hold, a second account is denied, and revoking progression blocks increases while
   independent easing remains available. Verify calendar/workout exports use the same updated prescription.
3. Complete the external MCP client's Entra/PKCE onboarding with only `Coach.Mcp`. Protocol tests do not prove Claude
   connectivity or the client's tool-confirmation settings. Validate read-only vs write/progression permissions and
   the owner review link for global calibration.
4. On a physical iPhone, verify feedback save/correction, returning from background, current targets, assessment,
   history and travel restore. Then follow the exact-SHA staging acceptance and owner-directed production release.

No real plan was imported, read or changed for development. Keep private plans, trips, measurements, IDs, credentials
and screenshots outside this public repository. Routine reviews must not replace a plan with another JSON import.
