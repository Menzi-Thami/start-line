# Run analysis

Every run can answer: how did I do, where did it change, what might explain it, what should I work on, and what has Taperday
done about it? The short version sits on the run page. **Full analysis** holds the rest, folded by question.

`RunAnalysis.Of` (Domain) works it out from fixed rules. `GET /api/v1/me/activities/{id}/analysis` runs it on every read. No AI is
asked, nothing is stored and no plan is changed. It works for any run Taperday still holds, old ones included.

## What it says

| Part | Where it comes from |
| --- | --- |
| Sections | 5 km each from 15 km, 2 km from 8 km, 1 km below that, with the last bit kept. Against the race target, or against the opening section when there isn't one. Only for runs meant to be one steady effort: workouts are compared part by part, first repeat against last |
| Where it changed | The kilometre where before and after differ most, if they differ by 8 s/km or more with at least 2 km on each side. Always shown with both paces |
| Pace against the target | On target within 2%. Quicker than that is said as quicker, never as on target, and only counts as going well when the run covered the race |
| Even pace | Its own claim: at least 4 full kilometres and every full section within 3% of the average. Otherwise the pace went up and down, or, with too few kilometres, it's listed as unknown |
| What might explain it | Only when something needs explaining, and only with evidence (below). Worded as "might" |
| What we can't tell | Weather, fuel and sleep are never recorded. Heart rate, height, recent training, how it felt and the target are listed when they're missing |
| Race target | A quick enough earlier run supports it. Only a hard one (a race, a time trial, or a run rated 8 or more) in the last six weeks can question it. A marathon needs 10 km or more |
| Training impact | Only a change the runner accepted from the review of this run's own week, when the run (uploaded or ticked) was there for that review to read. It gives the review's reasons and says it weighed the whole week. Otherwise no change is linked to the run |

## Evidence for each explanation

| Explanation | Needs |
| --- | --- |
| The start | The first section was 2% or more quicker than target, and the runner slowed later |
| The route | The slower part climbed at least 5 m more per km |
| Tired legs | Slowed in the second half with the heart rate no higher, or the runner reported cramps |
| Endurance | At least 3 long runs logged in the six weeks before, the longest too short for the distance, or recent ones fading |
| Missed training | At least 8 planned runs answered for, and 30% or more skipped |
| Tired going in | A run in the week before felt harder than planned, or left the runner sore, ill or hurting |
| Unwell, pain | The runner said so |
| The target | An earlier hard run pointed to a slower time |

## Races

A race is never marked missed, failed or cut short. The review shows distance, pace and finish time against the target, and asks
"Did you finish the race?". The answer is saved as the plan's race result, the same one the running journey uses. Distance alone
never confirms a finish, and the recording's own clock is only offered as a finish time from 99% of
the distance, and only used when the runner chooses it. It stays labelled as a watch time and isn't measured against the goal. Gaps are taken from the numbers on screen, so
20.3 of 21.1 km is 0.8 km short.

## Data

Strava runs are read only while Taperday holds them, and nothing worked out from them is kept. The training before a run is read from
check-ins and uploads only. Without heart-rate consent, heart rate is left out of every part.
