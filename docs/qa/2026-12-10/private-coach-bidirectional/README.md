# Bidirectional private coaching verification

Branch: `feature/private-coach-automation`, based on `95288d1`. This expands the initial easing-only pilot to
Progress / Hold / Ease. Tests use synthetic runners, injected clocks, fake providers and disposable loopback SQL.
No live owner plan, Garmin connection, production configuration or deployment was changed. The PR records the
final tested head, complete local results and GitHub CI status; earlier results belong to their stated commit.

| Sequence / boundary | Evidence |
| --- | --- |
| Comfortable quality -> progress | Two distinct comparable quality days explicitly on target and at least two RPE points below the prescription. The next eligible work pace becomes 3 seconds/km quicker. Reps, measured work, recovery, goal and past training stay fixed. Duration-based reps keep their seconds. |
| Missed targets -> ease intensity | Two comparable misses over seven days ease work pace 3 seconds/km without turning the workout into easy running. A later fresh pair of misses can follow a prior progression on the same persisted plan. |
| Hold planned progression/recovery | Unknown results, a single success, mixed results, already harder/easier written work, pain, cutbacks, return-volume jumps and taper cannot add another increase. Easy runs, strides, hills and effort-only work do not prove interval success. |
| Fatigue recovery | Existing repeated unusually hard RPE feedback can ease training without Garmin coaching access. A watch review is optional, not a dependency. |
| Separate consent | Old easing/write consent cannot enable progression. Each background direction works without assistant access. Assistant increases require both write and progression permission; revocation invalidates outstanding previews. |
| Freshness and replay | Edited target confirmation invalidates a proposal. Retry returns the same receipt. Shared automatic weekly budget and consumed evidence prevent repeated pace ratcheting, including after owner undo. Work pace remains within the written bounds. |
| Real persisted outputs | API -> SQL -> context/plan -> calendar and decoded FIT targets agree. Own target feedback survives account export. Existing plan identity, global zones, gym and logged history remain. |
| Feedback lifecycle | Save failure retains the answer, retry persists it, reload restores it and correction refreshes the assessment without a page reload. Offline target-only corrections remain queued until acknowledged; unknown is distinct from a miss. |
| Background freshness | App return, own feedback and visible polling refresh the active pilot. Newer writes invalidate older reads; late responses cannot cross accounts or overwrite the current plan. Hidden/unmounted screens stop polling. |
| Browser layout | Real React controls/hooks with synthetic API responses cover desktop and emulated phone, light/dark, 320/390/1440 widths, save/retry/reload/correction and permission persistence. |
| Existing boundaries | Ownership, MCP scope/issuer, provider-data exclusion, stale plan IDs, availability/restore, worker lifecycle and public/default-off behavior remain covered by the existing suites. |

The additive migration creates nullable `SessionCheckIns.TargetsMet`; existing rows remain unknown. Missing JSON
`AutoProgress` defaults false. API types are generated from the actual local OpenAPI document.

The following captures contain synthetic feedback, permissions and assessments only. They establish neither a real
external MCP client's OAuth onboarding nor physical iPhone behavior, forecast accuracy or staging acceptance.
Follow [the handover](../../../handovers/private-coach-automation.md) for the live rollout sequence.

![Private quality work feedback, light theme](private-work-targets-light-390.png)

![Private quality work feedback, dark theme](private-work-targets-dark-390.png)

![Progress assessment, light theme](private-assessment-progress-light-390.png)

![Hold after corrected feedback, dark theme](private-assessment-hold-dark-390.png)

Other captures record the same feedback at 320/1440 pixels and independent permissions in both themes.
