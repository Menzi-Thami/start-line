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

## Midweek goal-pace practice

So goal pace isn't left to the long run, a marathoner on five days a week or more also practises it midweek:

| When | Session |
| --- | --- |
| First half of Base | 3 × 1 km |
| Second half of Base | 2 × 2 km |
| Build | 3 × 2 km |
| Peak, between the block long runs | One stretch, 8 km in most plans, as in version 3 |

- It takes the place of a progression run, so there is no extra hard day. It never replaces a tempo or cruise intervals.
- Only in weeks of 35 km or more with an easy long run. Never in a cutback, an easier return week or a week with blocks.
- Not for new runners, in a week the coach held, or while long runs are fading or recent runs point to a slower time than the goal.

Over 20 weeks a 3:59 plan has about 52 km at goal pace (21 midweek, 31 in long runs) and a 3:29 plan about 62 km. Version 3
had 62.5 and 65, most of it in the last seven weeks.

## Fitness the runner has shown

A new plan is sized by goal, experience and distance. From then on the weekly review reads the runner's check-ins and uploads.
When they point to a slower time than the goal, the blocks come down to the ladder that time supports, from that week until a
newer reading says otherwise. Fitness ahead of the goal never makes them bigger: the coach offers a faster goal instead.

## Updating late in a plan

The first race-pace long run after an update may hold up to 6 km at goal pace with nothing behind it. More than that needs
recent proof: at most 3 km over the biggest goal-pace long run the runner finished in the last six weeks. Finished means a
rated check-in with at least 95% of the distance ("done" with no distance means the planned one), effort 8 or less, and no pain,
illness or cramps. Without it there is no offer, the runner keeps their plan, and the next review looks again. A check-in shows
the run was finished, not what each split was.
