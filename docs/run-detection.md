# Run detection and the outlook

Runners never have to mark a run as a race, a tempo or intervals. Taperday reads it from the recording.

## How a run gets its type

1. When a run is imported, `PaceBlocks.Find` turns its samples into a short outline: stretches of faster and slower running
   (`Activities.PaceBlocks`). The samples themselves are still discarded. The outline goes when the run goes.
2. On each read, `RunDetection.Of` compares that outline with the runner's other runs within 42 days: Easy, LongRun, Steady,
   Tempo, Intervals, TimeTrial, or Unclear. "Hard" means hard for this runner, so it needs at least three other runs.
   Nothing about the type is stored.

A few short walks in a hard effort don't make it intervals. A run that reads as intervals is read again with its faster stretches
joined where only a slower bit of up to 40 seconds came between them, no more than a tenth of the running on either side. Its time
and distance stay in.
When most of the stretches have another of their own length (repeats, ladders, mixed sets) they were repetitions, and nothing is
joined (`PaceBlocks.JoinBriefBreaks`). A rest under about 30 seconds may already be too short to show up at import. Runs already kept are read this way too. Joining only changes the
label: a joined stretch is never race evidence, because a short jog between repeats can look the same as a walk.

Strides, treadmill distances, downhill stretches and GPS jumps never count as evidence. A run imported before this was added
has no outline: a synced run gains one the next time it is fetched; an upload stays Unclear until it is uploaded again.

## What may inform a race time

Only one sustained effort: at least 3 km and 12 minutes without a break, hard for the runner and within 3% of their best recent
running. Easy runs and recoveries never do, nor does a repetition of any length: with another fast stretch at least a quarter as
long in the same run, each one had a rest before it. The runner's own word always wins: a run they called easy,
unfinished, painful or "training only" is out. An outlook resting only on detected efforts keeps low confidence, because a fast
run is not proof of an all-out one.

`GET /me/plans/{id}/outlook` gives this to every runner. It is worked out on each read, sent no-store and never kept, because a
synced run is a 7-day cache ([strava-sync.md](strava-sync.md)). It never feeds coaching calls, paces or an AI.

## Weekly distance

A week with nothing on record is unknown, not zero, and stays out of the typical week. A distance the runner typed in counts on days
with no longer recording; a week they said they skipped is a real zero. With fewer than three known weeks the outlook says the
records are too thin to judge endurance.

While Strava stays connected, each held run is fetched again before its 7 days are up, so the six weeks stay available. After a
disconnect or a week of failed refreshes they go, and only uploads and typed distances remain.

## Race goal and training target

`SavedPlan.RaceAim` is the finish the runner dreams of; `GoalTime` is what the plan trains for. Setting the first changes
nothing in training. The outlook judges both against the same estimate, once there is enough training on record. The target only moves when the runner accepts a suggestion.

## Not covered yet

- Heart rate and hills: a hard uphill effort at a slow pace is not recognised.
- Races over the marathon distance get run types but no race-time estimate.
- The training target does not move by itself.
