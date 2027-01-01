# Adaptive engine audit

Reviewed source: `a129ebba76a4fa0629f3cac6786db75fa95b4cde`, the verified `main` and `staging` heads on 1 January 2027.
The workspace initially held an older revision; findings below concern the fetched current source.
Synthetic fixtures only. No production database, Garmin account, Strava account or private runner prescription was read or changed.

## Findings against the proposed work

| Capability | What exists | Remaining work |
|---|---|---|
| Readiness-led mileage | Standard `WeeklyReview`, `StrongWeeks` and `WeeklyMileage` require three strong weeks and recovery before choosing distance, long-run structure or workout dose. Steps are 3/5/8/10%, bounded by experience, durability, planned peak and the generator. Private `WeeklyPlanner` can add up to 2 km to a long run plus one easy km, bounded by recent recorded load. | The private rules planner counted any two progressing reviews, including nonconsecutive weeks. Corrected in this change; details below. Private and standard coaching use different readiness policies, so neither should be described as one universal algorithm. |
| Durability | `Durability` reads independent check-ins/uploads. `WatchDurability` reads direct watch traces, including late pace deterioration, heart-rate decoupling, walking and the planned faster segments of long runs. Two finished long runs and sufficient race-relative distance are needed for a durable verdict. Missing evidence cannot establish durability. | Reuse these reads rather than build another drift calculation. Their thresholds are heuristics, not a race-readiness guarantee. |
| Training limiters | `WeeklyAssessments` separates speed, endurance and recovery; `RepAnalysis` and `RepeatProgression` assess repeated work. `PrivateObservedTraining` distinguishes recovery review, holding intensity and possible progression. Repeated measured misses can support a slower outlook. | There is no explicit, evidence-ranked primary limiter separating threshold, speed and endurance. The private speed read combines quality sessions. Add a reasoned limiter projection over existing evidence, with conflicting/thin evidence represented, before offering targeted threshold or durability changes. |
| Strength interaction | Standard strength routines reduce work in cutback/taper weeks. Private prescriptions have upper/lower classification, sets, duration, RPE, gym completions and moves. Recovery reads optional leg soreness. | The weekly engine does not consume gym completion/load history, attribute soreness to a lower-body session, reschedule quality around gym or edit gym. `WeeklyProposalRules.Apply` explicitly rejects gym edits. A scoped future-gym operation and its own validation/undo are needed; do not relax the shared history guard. |
| Periodisation | Generated plans have development/peak/cutback/taper/race phases; standard coaching can bring a recovery week forward, hold volume or restart after two short weeks. Private recovery proposals ease running; private increase guards protect the final 21 days. | Private weekly changes do not implement a dynamic multiweek phase schedule. `WeeklyEvidence` has no explicit recovery-week intent. Preserve deliberate recovery weeks before adding dynamic phase selection, and retain a race-anchored taper. |
| Home outlook and acceptance | Home already renders `PrivateCoachPilotPanel`/`TrainingOutlookBanner` and `PersonalCoachCard`. The outlook keeps goal, estimate, uncertainty and evidence distinct. Weekly recommendations show a before/after bundle with accept, keep and undo. | Extend the existing cards with a primary limiter and strength implications once those decisions exist. Do not add a second outlook or use a mock forecast as personal evidence. |

## Requested decisions versus current behavior

| Evidence pattern | Current behavior / gap |
|---|---|
| Strong intervals, fading long runs | The private weekly limits pause increases when endurance is `Fading`. Standard mileage sizing uses its smaller 3% step for fading if its other progression gates permit an increase. Neither amounts to an explicit endurance-limiter prescription. Reconcile this policy before recommending more volume on that pattern alone. |
| Strong long runs, weak tempo | Speed and endurance can disagree, but the speed read aggregates quality sessions. A specific threshold-development recommendation is still a gap. |
| Consistently comfortable training | Standard coaching checks three strong weeks, recovery and complete evidence. Private rules progression checks two weeks, recovery, durability and recent load. The correction below prevents interrupted or stale private history qualifying. |
| Heavy legs after strength | Heavy soreness strains private recovery and can ease running. No attribution to a completed gym session or gym-aware rescheduling exists. |
| Repeatedly missing pace targets | Measured work/repeat misses and effort feedback can hold or reduce training. The observed-training outlook can flag a slower target for review when repeated misses and the estimate agree. It does not silently change race ambition. |
| Excess accumulated fatigue | Standard coaching can bring a cutback forward after repeated struggle. Private recovery proposals can shorten easy/long work, and pain/illness can replace quality with easy running. This is bounded recovery adaptation, not a full dynamic phase scheduler. |

## Evidence paths and ownership

- Standard durable coaching: `CoachEvidence` accepts independent uploads and runner-authored answers. Strava activity completion and current totals are transient presentations, not durable weekly evidence.
- Private direct-watch coaching: `PersonalCoachRunner` scopes history to the configured runner and active saved plan, reads Garmin directly and prepares a weekly review. With weekly plans enabled, readable original files for the reviewed week enter the existing activity importer as independent upload evidence. Diagnostic reads do not import data. A missing original retains summary coverage without inventing pace assessment.
- Private owner outlook: `PrivateObservedTraining` can use currently held Strava recordings on read. Derived observations expire with the source. This path must remain distinct from persistent coaching and external assistant context. The recorded-on-Garmin flag on a Strava record does not change that provenance.
- Reads do not accept changes. Private activation, weekly acceptance, target changes and assistant previews have existing owner and stale-state checks. The canonical saved prescription feeds Plan, calendar and workout export.
- Repository presence proves implementation, not live settings, successful Garmin sync, a complete activity history or entitlement for a real account. The task supplied no authenticated coaching connector or private history export. Live provider access was not exercised.

Primary source paths:

- [Standard review](../../../../src/StartLine.Domain/Coaching/WeeklyReview.cs), [mileage](../../../../src/StartLine.Domain/Coaching/WeeklyMileage.cs) and [consecutive strong weeks](../../../../src/StartLine.Domain/Coaching/StrongWeeks.cs).
- [Durability](../../../../src/StartLine.Domain/Coaching/Durability.cs), [watch durability](../../../../src/StartLine.Domain/Coaching/WatchDurability.cs) and [three assessments](../../../../src/StartLine.Domain/Coaching/WeeklyAssessments.cs).
- [Private rules planner](../../../../src/StartLine.Domain/Coaching/WeeklyPlanner.cs), [proposal guard](../../../../src/StartLine.Domain/Coaching/WeeklyProposal.cs) and [worker/acceptance](../../../../src/StartLine.Application/Features/PersonalCoach/PersonalCoach.cs).
- [Observed training](../../../../src/StartLine.Domain/Coaching/PrivateObservedTraining.cs), [Home](../../../../client/src/features/runner-home/Home.tsx) and [outlook](../../../../client/src/features/private-coach/TrainingOutlookBanner.tsx).

## Corrected readiness defect

The rules planner used a count of all `Progress` reviews in its supplied history. A recent progressing review plus a three-week-old progressing review could propose the synthetic 48 → 51 km week despite an intervening `Hold`, `Ease` or absent review. Duplicate reviews and an entirely stale history also passed. Five regression cases reproduced this against the audited base.

The distance/long-run progression branch now requires exactly one progressing review for each of the two immediately preceding calendar weeks, and the supplied latest review must target the week being planned. Review order does not matter. The existing two-week threshold is named `ProgressWeeks`; it is not replaced with a new mileage policy. Recovery reductions and benchmark scheduling retain their existing separate rules. Standard coaching, optional advisor eligibility, historical calls, generator versions, flags and saved prescriptions are unchanged.

This is a correction to newly evaluated private rules proposals. It does not rewrite or invalidate already saved recommendations. Extending a shared readiness policy to optional provider candidates, benchmarks and acceptance of older proposals needs a separate, explicit decision and tests.

## Personal implementation prerequisites

No personal prescription is included in this public audit. Before a personal recalculation:

1. Verify the active private plan, race date, runner-local date, training target and separate race ambition through an authenticated owner export/context.
2. Reconcile at least four to six completed weeks: measured versus prescribed distance, partial/unknown coverage, extra runs, deduplication, recent long runs, assessed quality work, RPE, pain and recovery. Keep an older peak outside the recent baseline.
3. Inspect gym dates, upper/lower work, completion, effort and current leg soreness. Unknown gym fatigue cannot be treated as readiness.
4. Produce an exact future-only comparison using the canonical prescription: weekly totals, long-run dose, explicit steps/paces and taper. Keep completed work and stable identities. Do not increase distance, quality intensity and strength together.
5. Present the resulting proposal in the existing owner review flow. Owner acceptance in Taperday remains the plan-write boundary. Verify reload, calendar and watch-export agreement after acceptance.

Without that evidence, neither a mileage ladder nor a race target can be validated. A stated ambition and an illustrative schedule are inputs to review, not observations of completed training.

## Revised delivery sequence

| Work | Concrete next deliverable |
|---|---|
| A — audit and readiness correction | This source map, a reproduced/fixed private progression defect, current tests and an explicit live-data gap. |
| B — limiter assessment | Reuse existing durability/repeat reads; add an evidence-ranked speed/threshold/endurance/recovery recommendation. Cover strong intervals with fading long runs, strong endurance with weak tempo, conflicting evidence and insufficient history. |
| C — strength and phase interaction | Read eligible gym history; introduce narrowly scoped future lower-body easing/moves with preview/accept/undo; protect recovery intent and taper. Recheck fresh fatigue and avoid simultaneous load increases. Keep private behavior server-gated. |
| D — personal plan and Home | Use verified private history to recalculate, surface the limiter and exact approved changes in existing cards, then test full persistence and export journeys. Enabling this for other runners is a separate rollout decision. |

These are remaining deltas. Much of the originally proposed B–D functionality already exists and should not be reimplemented.

## Verification ledger

All tests use synthetic data. Baseline: 2,824 Domain and 354 Application tests passed. The five new negative-history tests failed before the correction; all 41 `WeeklyPlannerTests` cases passed after it, including unchanged valid progression, easing, taper, stale acceptance and undo behavior.

Runtime/test source checked: `e4f3502922f093e7e5bf41046432f6f2f3c89094` (the working tree committed at that revision). Subsequent changes to this report are documentation only.

| Check | Result |
|---|---|
| `dotnet format StartLine.slnx --verify-no-changes --no-restore` | PASS |
| `dotnet build StartLine.slnx --configuration Release --verbosity quiet` | PASS — zero warnings/errors |
| Full Domain suite, Release | PASS — 2,830; zero failures/skips, including frozen generator snapshots |
| Full Application suite, Release | PASS — 354; zero failures/skips |
| Full Architecture suite, Release | PASS — 11; zero failures/skips |
| Full SQL Integration suite, Release | PASS — 737; zero failures/skips, disposable loopback SQL Server 2022 only |
| EF `has-pending-model-changes`, Release | PASS — no pending changes; existing pinned EF tool warns that it is older than the runtime |
| Client `npm ci`, lint and typecheck | PASS — lockfile install, no dependency changes |
| Full client `npm test -- --maxWorkers=1 --testTimeout=30000` | PASS — 186 files / 1,539 tests |
| Client production build and `npm audit --audit-level=high` | PASS — zero vulnerabilities; existing bundle-size warning |
| `playwright test e2e/weekly-plan.spec.ts --reporter=line` | PASS — 6 desktop/phone cases, light/dark, widths 320/390/820/1440; review → refused accept → retry → undo and decline. Installed Chromium, synthetic API fixtures. |
| Audit's 12 source links and `git diff --check` | PASS |
| Disposable test service and credential cleanup | DONE — removed only this task's SQL container and generated credential files |

The backend suites total 3,932 passing tests. The browser fixtures establish UI behavior, while the independent SQL suite establishes persistence/ownership behavior; neither is an authenticated live-owner journey.

Not run: the complete `scripts/check.sh` invocation, full Playwright/connection-engine matrices, physical devices, deployed staging, real providers or a private-owner plan audit/activation. Local secret scanning was not available; the PR's exact-head CI and secret scan remain review gates. No merge, release, entitlement or runtime configuration change was made. Local suites do not establish live-provider delivery or the accuracy of an individual training recommendation.
