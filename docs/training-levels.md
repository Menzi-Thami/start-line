# Training levels (generator version 5)

New plans ask how hard they should be: **Easy**, **Medium** or **Hard**. The runner decides. Taperday suggests a level from how
much they already run and shows what each one asks before they choose. The code is `TrainingPlanGenerator.Levels.cs`; the rules
have named tests in `EngineV5Tests`, most of them checked over several hundred runners at once.

There are two choices, and the second follows the first unless the runner says otherwise:

- **Level** sets how far the week, the everyday runs and the long run grow.
- **Workouts** sets how many hard days there are and how long the hard sessions get. Hard distance with Medium workouts is fine.

A level never changes a pace. Paces come from the goal and the runner's fitness, as in every version.

## How long the runs get

The longest of each kind in a marathon plan, in kilometres, warm-up and cool-down included. These are ceilings: a plan only
reaches them when the runner's week, time and pace leave room.

| Run | Easy | Medium | Hard |
| --- | --- | --- | --- |
| Recovery | 6 | 8 | 10 |
| Easy | 8 | 12 | 16 |
| Tempo, cruise, progression, race pace | 9 | 12 | 16 |
| Intervals, fartlek, hills | 8 | 11 | 14 |
| Long run | 26 | 31 | 34 |

| Longest run by race | Easy | Medium | Hard | Time limit |
| --- | --- | --- | --- | --- |
| 5 km | 8 | 10 | 12 | 1 h 30 |
| 10 km | 11 | 14 | 17 | 1 h 45, Hard 2 h |
| Half marathon | 17 | 20 | 23 | 2 h 30, Hard 2 h 45 |
| Marathon | 26 | 31 | 34 | 3 h 15, Medium and Hard 3 h 30 |
| Ultra, up to 60 km | 32 | 37 | 40 | 4 h 30 |
| Longer ultra | 36 | 40 | 45 | 5 h |

A long run stops at the distance or the time, whichever comes first, so a slower runner's Medium and Hard can come out alike.
The app says so when they do (`LevelChoiceDto.SameAs`).

## What stays the same at every level

- A week is at most 10% over the last full one, on the distance the week really adds up to.
- The long run is at most half the week. On three or four runs a week that is often what decides how long it gets.
- Every fourth week is lighter (every third for a new runner), and the taper only comes down.
- An easy run stops at 90 minutes. Only a regular or experienced runner goes longer, up to two hours: on few run days, or when
  that is already their everyday run.
- All the week's hard running, the long run's included, stays at about a third of the distance.

## Rules that are new

- **The long run has its own track.** It grows by 2 km a full week, or a tenth once it is over 20 km, and arrives at its longest
  just before the taper. It no longer follows from the size of the week.
- **Daily runners start from their usual run.** On six or seven days a week, Medium and Hard keep everyday runs at about what the
  runner does now, shortened only as far as the 10% limit asks. Easy makes no such promise: it grows to at most 90% of what they run now when that is more than the level's.
- **Hard days.** Easy has one a week, Medium two. Hard has three (two midweek and a long run with faster running in it) for a
  regular or experienced runner on five or more days who already runs 40 km a week, except before a marathon, whose long runs
  carry more of the goal-pace work. Someone whose build had no room for hard running gets none in the taper either.
- **The long run waits before the hard session goes.** In a small week the long run stays where it was rather than push out the
  week's one hard session, so a harder level doesn't come out with less in it.
- **After time away** each week grows by at most 10% over the biggest really in the plan, and the long run by its usual step over
  the longest. It keeps growing until the taper; versions 1 to 4 hold it near its old length. A plan that loses much of its
  build says so with its own numbers (`break-cuts-build`).
  Another break on the way back carries on from there, so one more day off doesn't start it again, and an easier week is easier
  than the weeks since the break, not than the ones first written.
- **Ultras** get a medium-long run the day before the long run, never on three runs a week.
- **When it doesn't fit**, the plan says so in a warning (`level-not-reached`, `long-run-time-limit`, `long-run-share`,
  `hard-for-new-runner`, `hard-for-you`) and gives the safe plan rather than the level's numbers.

## The suggestion

`SuggestLevel` goes by the usual week and longest run. For a saved plan it uses the last six weeks the app holds, the runner's own
entries included, with weeks that have nothing on record left out. It is worked out on every read, returned `no-store` and never
saved or logged, as some of it may come from synced runs.

## Changing it later

*Change my plan → Make it easier or harder* shows the new weeks before anything is saved, and saves exactly what was shown (a token
ties the two together). The change starts next Monday; this week and everything before it stay as they were.

- The new weeks start from the plan's own numbers, the bigger of its last two normal weeks (`PlanSwitch`), so it holds no
  recorded distances. A week a break touched doesn't count as normal.
- Making it harder is refused when there is no time to build, after illness or pain, or when it would open with more running at
  goal pace than the runner has logged. None of that holds back a runner who wants it easier.
- A rebuild made while a change is still ahead has the last word, and undoing it puts the change back.
- Saving other answers over a plan can't change its level (`409 level_unchanged`), because the runner has to see the weeks first.

## Older plans

Plans on versions 1 to 4 stay as they are, checked byte for byte in `GeneratorFrozenSnapshotTests`. They move to version 5 only
when the runner chooses a level and accepts the preview. The weekly review's own upgrade offer stops at version 4 for that reason.
Plans whose weeks would move if they changed are told their next plan can have a level.

Private coaching plans don't have levels.

## Marathon taper check

The three-week taper includes race week. The generator budgets 75%, 60% and 35% of its taper baseline for running before the race. Session sizes, partial weeks, breaks and schedule changes can alter the actual totals. The calendar compares the last three scheduled weeks with the preceding week, then shows each as a share of the highest earlier training week. It excludes strength and the race itself. For private plans the same check reads the prescription without rewriting it.

Long-run duration uses the midpoint of the scheduled pace range, falling back to the long-run zone. This is an estimate for steady running, without stops or adjustments for faster segments.
