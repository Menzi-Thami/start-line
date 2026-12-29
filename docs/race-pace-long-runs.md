# Race-pace long runs (generator version 4)

Marathon plans built from version 4 have blocks at goal pace inside some long runs. How much depends on the runner: their goal,
their experience, and how far they run. Before this, every marathoner got nearly the same amount (7 to 9.5 km in one stretch at
the peak). The code is `TrainingPlanGenerator.RacePaceLongRuns.cs`; each rule below has a named test in `EngineV4Tests`.

## The rule

| Runner | Blocks at goal pace, in order |
| --- | --- |
| Goal of 3:30 or faster | 2 × 3 km, 2 × 4 km, 3 × 4 km, **3 × 5 km** |
| Goal of 4:00 or faster | 2 × 2 km, 2 × 3 km, 3 × 3 km, **3 × 4 km** |
| Goal of 4:30 or faster | 2 × 2 km, 3 × 2 km, **3 × 3 km** |
| Slower, or new to running whatever the goal | 2 × 1 km, 2 × 2 km, **3 × 2 km** |

- **Every other long run is easy.** Blocks go in every second full week of Build and Peak, counted back from the last full week
  before the taper, so the biggest session lands about three weeks before the race. Cutback weeks, the base phase and the taper
  always have an easy long run. Fast-finish long runs are no longer written into marathon plans.
- **One step at a time.** A plan with more race-pace weeks than steps repeats the first step. A shorter build may start one step
  up, never more, so it can stop short of the biggest session.
- **Room for it.** The blocks are at most 60% of the long run and 25% of the week, and need a long run of 14 km or more.
  A runner on low volume therefore gets a smaller step, or an easy run.
- **The rest of the run is easy:** half of it before the blocks, 1 km after each block, and the remainder to finish.
- **One other hard session that week.** The second hard session becomes easy running with strides, and there is no midweek
  goal-pace run in the same week.
- Long-run distances, weekly growth (10% at most), cutbacks and the taper follow the same rules as version 3.

## Other distances

Half marathons and shorter are unchanged. A half's goal pace is close to threshold, it already has goal-pace repeats midweek
and a goal-pace stretch in its peak long runs that grows with the run, so more would add strain without a clear gain. 5K and
10K are raced on speed, not on long runs. Ultras train on time on feet and back-to-back days.

## The weekly coach

- A tired or unwell runner, a week that was too much, or long runs that have been falling apart: the long run becomes an easy
  one. This is the coach's existing easing. As always, the runner sees it first and decides.
- Otherwise the coach leaves the blocks as written. They are already sized to the runner, so it no longer swaps them for its own
  general formats, and it doesn't suggest a quicker long run the week before them.
- If the runner accepts an easy long run in place of the blocks, the next race-pace long run does that step instead of jumping
  past it. After "Replan from here", the ladder starts low again.

## Plans already running

Versions 1, 2 and 3 never change. A runner on an older version is offered the update in their weekly review, with every changed
week shown. Nothing changes until they accept, and past sessions stay as they were. The offer needs a good week behind it (ready,
every run done, no pain) and a week ahead that stays within its limits. Where version 4 asks for the same training, such as
a version 3 10K, there is no offer.

## Midweek practice and late upgrades

Regular and experienced marathoners starting at 35 km a week or more on at least five days can rehearse goal pace in an existing second workout slot. The second and sixth base weeks use 3 km. Eligible build weeks use 5 km when the week has at least 35 km. The usual volume fit may drop the workout. No extra hard day is added. Cutbacks, easier returns, block weeks, coached long-run choices and volume holds exclude this substitution.

When the weekly review has a slower race estimate than the goal, its week uses the more conservative ladder and skips the midweek substitution. Without an estimate the initial plan uses experience, volume and goal. The estimate cannot increase the prescribed ladder.

The first future marathon block after an upgrade may contain up to 6 km without previous evidence. Beyond that, defer the upgrade if it adds over 3 km to the largest qualifying race-pace long-run dose in the previous six weeks. Use only a matching completed check-in with at least 95% of the distance, effort 1–8 and no pain warning, illness or cramps. This estimates completed work from the prescription and the runner's report. It cannot verify individual splits. These limits are coaching defaults under test.
