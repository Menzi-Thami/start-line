# Claude handover: restore tempo and interval pace comparisons

Status: **implemented in this PR** (see the PR description for what was and wasn't tested). Continue this draft PR and branch rather than opening a competing fix.
The owner explicitly asked for a PR that Claude can finish. This commit changes documentation only; it does not repair
runtime behavior, alter a runner's plan or deploy anything. Keep the PR draft until the acceptance below is met.

Inspected baseline: staging `19ff68d3ed6c820fbcf4784ef78809a42dfaadc3`, including merged PR #372. Production was still
`95288d1` when this handover was prepared; this is a source-control observation, not a live deployment verification.
Recheck the latest refs before coding. PR #372 changes weekly coaching, not the assessment code responsible here.
The original review finding is [on #372](https://github.com/Menzi-Thami/start-line/pull/372#issuecomment-7598559804).

Read [AGENTS.md](../../AGENTS.md), [CLAUDE.md](../../CLAUDE.md),
[engineering principles](../../.claude/rules/engineering-principles.md), [testing](../testing.md),
[shipping](../how-we-ship.md) and [the previous scoring matrix](../qa/2026-12-05/session-purpose-scoring.md).
This correction refines the earlier scoring policy. Preserving uncertainty does not require hiding every useful
comparison; restoring comparisons must also preserve the protections against false rep grades.

## Problem and required outcome

The easy-run/strides fix removed misleading pace penalties and the universal Target missed score. However, it also
suppresses every pace comparison for repeated quality work, including sustained timed tempo blocks. A runner can see
recorded work pace but no prescribed range or useful interpretation: all work rows say Not pace-assessed, just like
recovery. The implementation must distinguish sustained quality work from short strides and supporting running.

Restore useful comparisons of prescribed work pace and observed pace, with explicit confidence. The runner should
understand what the work targets were and how the recorded work compared without completing another questionnaire.
A pace observation does not establish subjective effort, exact rep completion or a successful whole workout.

This correction applies to the shared run-analysis experience for supported generated and private plans. It is not
permission to enable the private coaching pilot for other users or change its automatic-writing permissions.

## Confirmed cause

1. In [SessionAssessment.cs](../../src/StartLine.Domain/Activities/SessionAssessment.cs), `Assess` requires `!repeated`
   in `canObserve` and excludes `SessionPurpose.Intervals`. Consequently even long, fully covered work windows with
   valid frozen guide paces cannot yield a comparison.
2. `MeasuredSteps` reconstructs from persisted `WorkoutExecution.Stages`. `WorkShape.Reps`, ambiguous multiple work
   sections and separated work set the repeated flag. Removing only the explicit Interval-purpose exclusion will not
   repair repeated tempo work; removing only the repeated flag will not repair Interval-purpose work.
3. In [WorkoutStages.tsx](../../client/src/features/activities/WorkoutStages.tsx), the API observation becomes the
   generic Not pace-assessed pill. The row displays planned duration/distance and measured pace, but not the frozen
   work-pace range. Supporting parts deliberately take the ungraded path; preserve that distinction.
4. Existing tests intentionally assert that all inferred repeated stages are NotPaceAssessed. Refine those tests to
   distinguish a qualified comparison from a definitive grade; keep their protection against invented rep completion.

These findings are from source inspection. The live recording's frozen guide, sample quality and watch laps were
not inspected. The customer's screenshots and actual measurements must not be committed or used as public fixtures.

## Required behavior

| Session or part | Expected treatment |
| --- | --- |
| Easy/recovery running | Preserve one-sided easy guidance. Slower easy running is not a missed target. Pace cannot establish how easy it felt. |
| Short strides | Keep relaxed, effort-based guidance. No strict pace grade from short GPS slices. |
| Warm-up, recovery and cool-down | Keep measured values visible and supporting purpose clear. Walking/standing recovery is valid; no Too slow penalty or equal-part contribution to workout success. |
| Sustained tempo/threshold work | Display frozen prescribed work range, observed pace and an appropriate qualified comparison. A repeat container alone must not suppress this. |
| Sustained timed or distance intervals | Provide useful pace comparison when the measured window and target support it. Label inferred boundaries and comparisons Estimated; do not certify the actual rep from start-aligned windows. |
| Short, partial or uncertain interval work | Show available measurement/target and the specific limitation. Do not force a comparison solely because some number exists. |
| Hills/effort-only work | Preserve purpose-specific effort guidance. Do not invent flat-road targets or borrow a goal-race band. |
| Missing target, recording detail or ambiguous run match | Explain the missing evidence. Missing is not failure; legacy payloads cannot revive generic grades. |
| Race/progression/long-run faster blocks | Preserve their distinct existing assessment and clock rules; work comparisons cannot turn easy sections into race-pace tests. |

An illustrative work row could read: Work 8:00; Guide 5:35–5:50/km; Observed 5:42/km;
Estimated: within guide. This example is constructed, not the owner's workout or prescribed pace.
The exact copy may change, but the distinction between target, observation and confidence must remain obvious.
Faster is descriptive, not automatically better: overpacing controlled tempo work must not earn a stronger success label.

## Implementation checklist

- [ ] Separate eligibility for an **estimated pace comparison** from eligibility to assert **verified execution**.
  Do not fix the problem by indiscriminately enabling the retired generic grade on every repeated step.
- [ ] Define and test useful sustained-work eligibility: Run/work purpose, finite ordered frozen guide, usable
  measured pace and sufficient trustworthy recording coverage. Review the existing 180-second continuous threshold,
  short-effort rule and sample-quality checks; keep thresholds named and explain any changes with tests.
- [ ] Handle partial coverage and pause/alignment uncertainty explicitly. Review moving versus elapsed clocks in
  `WorkoutExecution`; do not silently reinterpret saved measurements or claim a paused window is an exact watch lap.
- [ ] Keep start-aligned observations Estimated/Inferred. `AssessmentConfidence.Recorded` is reserved for independent
  verified evidence; file format, kilometre auto-laps, window coverage and a runner's rating alone are not proof of
  structured rep alignment. Genuine lap support can be separate work; restoring useful qualified UI feedback should
  not depend on pretending that this pipeline already exists.
- [ ] Show the original work target beside each eligible work observation, in the runner's units. Use the frozen
  stage/prescription snapshot, not the runner's current plan, updated zones, race goal or words parsed from notes.
  Missing historical targets stay missing. Preserve existing pace tolerances; do not double-apply rounding/grace.
- [ ] Explain why a work part cannot be compared instead of showing the same uninformative pill on all work and rest
  rows. Supporting parts remain ungraded; a real work comparison is visually and accessibly distinct from recovery.
- [ ] Keep the top assessment and row observations consistent. Where only estimated windows exist, any summary must
  say so and consider all relevant work. One fastest rep, full total distance or covered time is not a whole-workout
  pass. Do not restore Target missed, an equal-part percentage or a recovery-weighted target count.
- [ ] Verify reload behavior. `PlannedSessionMatch.Steps` is transient; reconstruct safely from frozen persisted
  stages after serialization, for both repeat and flattened representations. Existing recordings should improve on
  read without re-upload, retrospective plan edits or rewritten raw recordings.
- [ ] Preserve list/detail/upload consistency through canonical DTO mapping, ambiguous-run safeguards and source
  expiry. Do not create check-ins, ratings, completion answers, benchmarks or durable coaching evidence from UI
  comparisons. Estimated comparisons must not trigger automatic intensity increases/reductions as verified facts.
- [ ] Keep legacy and missing API responses usable. Prefer the existing confidence/alignment model if adequate.
  If extending the contract, regenerate actual OpenAPI types and test compatibility; no migration is expected for
  a read-time assessment change. Explain and test any justified storage change separately.
- [ ] Update the old scoring matrix and relevant activity documentation to describe qualified repeated-work
  observations. Audit run highlights/summary alongside rows so another component cannot contradict the new policy.

## Code map

| Area | Starting point |
| --- | --- |
| Assessment policy and persisted-step reconstruction | [SessionAssessment.cs](../../src/StartLine.Domain/Activities/SessionAssessment.cs) |
| Inferred windows, timing and sample validity | [WorkoutExecution.cs](../../src/StartLine.Domain/Activities/WorkoutExecution.cs) |
| Frozen prescription and activity | [PlannedSessionMatch.cs](../../src/StartLine.Domain/Activities/PlannedSessionMatch.cs), [Activity.cs](../../src/StartLine.Domain/Activities/Activity.cs) |
| Canonical API payloads | [ActivityDtos.cs](../../src/StartLine.Application/Features/Activities/ActivityDtos.cs) |
| Matching ambiguity/read safeguards | [Activities.cs](../../src/StartLine.Application/Features/Activities/Activities.cs) |
| Per-part UI and responsive layout | [WorkoutStages.tsx](../../client/src/features/activities/WorkoutStages.tsx), [workout-stages.css](../../client/src/features/activities/workout-stages.css) |
| Top assessment and explanations | [SessionAssessmentCard.tsx](../../client/src/features/activities/SessionAssessmentCard.tsx), [session-assessment.ts](../../client/src/features/activities/session-assessment.ts) |
| Domain regressions | [SessionAssessmentTests.cs](../../tests/StartLine.Domain.Tests/Activities/SessionAssessmentTests.cs), [WorkoutExecutionTests.cs](../../tests/StartLine.Domain.Tests/Activities/WorkoutExecutionTests.cs) |
| Import/detail/list/reload and ownership | [ActivityImportTests.cs](../../tests/StartLine.Integration.Tests/ActivityImportTests.cs) |
| Component regressions | [WorkoutStages.test.tsx](../../client/src/features/activities/WorkoutStages.test.tsx) |
| Real browser sequence fixture | [session-purpose-scoring.spec.ts](../../client/e2e/session-purpose-scoring.spec.ts), [fixture](../../client/e2e/fixtures/session-purpose-scoring.tsx) |

## Synthetic reproduction and required acceptance matrix

Construct a paced quality session with easy warm-up/cool-down, three eight-minute work blocks and walk/jog recovery.
Use an invented work guide of 335–350 seconds/km and work-window observations of 342, 380 and 308 seconds/km. These
illustrate within, slower and faster than the guide under the current tolerances. The baseline suppresses all three
comparisons. Supply adequate samples and coverage; separately vary them to exercise the unavailable cases.
Do not import the owner's recordings or copy screenshot measurements into the repository.

| Test sequence | Acceptance |
| --- | --- |
| Timed tempo repeats with valid targets and coverage | All eligible work windows show target/observation/Estimated comparison; recovery stays ungraded. |
| Equivalent sustained distance intervals and timed intervals | Session type/Repeat encoding alone cannot blanket-disable useful comparisons. |
| A single continuous tempo block | Existing qualified behavior still works; warm-up/cool-down are not scored. |
| One fast rep plus slower remaining work | The fast rep cannot make the session a pass or hide other work observations. |
| Easy run plus short strides with variable/walking recovery | No Too slow penalties, false failures or equal-part success score. |
| Very short reps, partial work, stationary recovery, pauses, bad GPS/sample gaps | Specific uncertainty/coverage treatment; no invented confirmed rep or pass. |
| Missing/nonfinite/reversed guide or pace; unknown/legacy API response | Safe missing-data display; no guessed target or green fallback. |
| Boundary paces and kilometre/mile formatting | Tolerances apply once and numeric meaning stays consistent through conversion/rounding. |
| Nested Repeat versus flattened windows; JSON serialization with transient steps gone | Same observation/confidence from the same frozen data. |
| Import -> SQL -> detail/list -> reload -> edit current plan zones -> reopen | Historical guide and raw execution remain stable; no reimport needed and no historical data rewritten. |
| Extra/ambiguous run on one date and expired/deleted recording | Existing matching/source guards remain; unavailable does not become a failed workout. |
| Failed load -> retry -> reload -> account switch with delayed response | Correct assessment returns after retry and no previous owner's data survives the switch. |
| Work rows in both themes at 320/390/820/1440 widths, keyboard and screen reader checks | Clear work/recovery hierarchy, usable target/pace labels, no overflow and adequate contrast. |
| Assessment read -> weekly review/automatic-coach evidence read | Display estimates do not fabricate check-ins or become verified completed-rep evidence. |

Do not merely change all old assertions from NotPaceAssessed to WithinGuide. Add positive and negative sequences that
name the intended distinction. Browser fixtures exercise real components; SQL tests separately establish persistence,
ownership and canonical API behavior. Record remaining live/provider/device gaps honestly.

## Validation and completion protocol

This documentation commit has only source inspection and documentation/link checks. **No new runtime fix or test pass
is claimed.** Existing green checks on #372 or the earlier pilot do not establish this correction.

For implementation, start with the relevant domain tests, activity API/import tests, WorkoutStages component tests and
`session-purpose-scoring.spec.ts` in Chromium. Run lint/typecheck and the production build. Use synthetic recordings,
injected clocks and disposable local SQL only. Apply [docs/testing.md](../testing.md), then run the complete
`scripts/check.sh` for the implemented head before merge, including architecture, API/SQL and browser journeys.
Copy checks and PR CI must also pass. A browser dependency-install failure is infrastructure evidence, not a reason to
skip scenarios, weaken assertions or claim tests ran. Rebase on current staging and rerun checks affected by changes.

Completion checklist:

- [x] Confirm root cause and preserve the review reference.
- [x] Supply this implementation contract, code map, synthetic reproducer and sequence matrix.
- [x] Implement the domain/API/UI correction in this same PR.
- [ ] Add the positive/negative, persisted reload and browser regression coverage above.
- [ ] Record the exact implemented/tested commit, full check outcomes, intentional existing skips and synthetic
  phone/desktop screenshots. Keep generated captures in test-results or a dedicated synthetic QA directory.
- [ ] Rewrite the PR title/body for the final implementation, mark ready and complete staging acceptance.
- [ ] Promote to production only through the normal owner-authorized release after staging acceptance.

Keep this scope separate from weekly scheduling, suggest-versus-automatic coaching decisions, Garmin/Strava
onboarding and the private MCP pilot. Coordinate any shared evidence types with those changes, preserving source
retention and consent. The owner requested this handover for Claude to implement; do not merge documentation alone
as if it restored the production assessments.
