# How it went: the run's rating

Every finished run opens with "How it went": a rating, the checks behind it and one thing to take away. It answers "did I run
this well?" for the session that was planned. It is not the runner's own 1–10 effort score ([post-run rating](post-run-rating.md)),
and nothing uses it to change a plan.

`RunRating.Rate` (Domain) works it out on every read from the recorded run, its session assessment and the runner's own max
heart rate. It is never stored, so nothing from Strava is kept by it. The Runs list shows the same rating as a tag.

## The checks

| Check | Which runs | Good when |
| --- | --- | --- |
| Distance | All planned runs | The planned distance was run. Easy and easy long runs shouldn't go well over it either |
| Pace | Runs with a pace to hold | Easy: no quicker than the easy limit, and slower is always fine. Workouts: every work part on its guide |
| Heart rate | Easy runs, and long runs with no faster part | The average is within 76.5% of max heart rate, or 5 beats more for a long run |
| Steadiness | Long runs with no faster part | Heart rate drifted no more than 5% for the same pace |

A planned time trial (a session with "time trial" in its title) is judged on its quickest time over exactly its distance, wherever in the recording it was run and with the
clock running through any stop (`RecordedTrial`, the same time the coach uses). The running before and after it is support and
isn't judged. A trial that beats its target is good, not "too fast". Warm-ups, recoveries and strides are never marked.

## The rating

- **Nailed it**: every check is good.
- **Good run**: one check to watch.
- **Off plan**: two or more to watch, or less than 75% of the planned distance.
- **Not rated**: races, hills, extra runs, days with two runs, and recordings without enough detail. The card says which.

A paused watch doesn't stop a run being rated: a gap in which the distance hardly moved (20 m at most, and slower than 1.8 km/h)
is a pause. A gap with running missing, or a pause in a timed recovery with the runner still jogging when the next repeat was due, still leaves the workout's parts, and the rating, out. The parts are worked out when a run is
imported, so a run kept from before this needs fetching or uploading again.

Missing evidence is left out, never marked down, and distance alone doesn't make a rating. Heart rate is only checked with the
runner's consent and a max heart rate they set themselves; the card offers to add one. The technical detail (completion,
execution, confidence) is folded under "How this is worked out".

Races have their own [race review](run-analysis.md) instead of a rating. The words never offer a reason (heat, hills, tired legs)
that the run’s own data doesn’t show.
