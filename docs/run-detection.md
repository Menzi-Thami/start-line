# Run detection and the outlook

Runners never have to mark a run as a race, a tempo or intervals. Taperday reads it from the recording.

## How a run gets its type

1. When a run is imported, `PaceBlocks.Find` turns its samples into a short outline: stretches of faster and slower running
   (`Activities.PaceBlocks`). The samples themselves are still discarded. The outline goes when the run goes.
2. On each read, `RunDetection.Of` compares that outline with the runner's other runs within 42 days: Easy, LongRun, Steady,
   Tempo, Intervals, TimeTrial, or Unclear. "Hard" means hard for this runner, so it needs at least three other runs.
   Nothing about the type is stored.

Strides, treadmill distances, downhill stretches and GPS jumps never count as evidence. A run imported before this was added
has no outline: a synced run gains one the next time it is fetched; an upload stays Unclear until it is uploaded again.

## What may inform a race time

Only one sustained effort: at least 3 km and 12 minutes without a break, hard for the runner and within 3% of their best recent
running. Easy runs, recoveries and single repetitions never do. The runner's own word always wins: a run they called easy,
unfinished, painful or "training only" is out. An outlook resting only on detected efforts keeps low confidence, because a fast
run is not proof of an all-out one.

`GET /me/plans/{id}/outlook` gives this to every runner. It is worked out on each read, sent no-store and never kept, because a
synced run is a 7-day cache ([strava-sync.md](strava-sync.md)). It never feeds coaching calls, paces or an AI.

## Race goal and training target

`SavedPlan.RaceAim` is the finish the runner dreams of; `GoalTime` is what the plan trains for. Setting the first changes
nothing in training. The target only moves when the runner accepts a suggestion.

## Not covered yet

- Heart rate and hills: a hard uphill effort at a slow pace is not recognised.
- Races over the marathon distance get run types but no race-time estimate.
- The training target does not move by itself.
