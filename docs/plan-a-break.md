# Plan a break

Time away from training, planned ahead or entered afterwards. It works for every saved plan, private prescriptions included.

## Where it lives

- **Plan › Change my plan › Plan a break**, and **Plan a break** on any day ahead (with that day as the first one away).
- **Home**: while away, when training resumes with *Resume early* and *Extend break*; on return, *Ready to train* or *Need more time*.
- **New plan**: *Any holidays before your race?* Easier weeks are placed around holidays of four days or more.

## How it works

A break is stored on the saved plan (`SavedPlan.Breaks`) and laid over it each time it's read (`TrainingBreaks`, `PlanBuilder`). The plan underneath,
and a private prescription's own sessions, are never rewritten, so changing or cancelling a break puts them back.

1. **Preview** (`POST /me/plans/{id}/breaks/preview`) shows the goal, its difficulty, the return week and the first long run back, before and after.
2. **Save** (`POST /me/plans/{id}/breaks`) takes the preview's token. A plan that changed since gives 409.
3. `DELETE .../breaks/{breakId}` takes back a break that hasn't started, or one entered after it began. `.../welcome-back` ends the question on Home.

| Days away | Way back |
|---|---|
| 1–3 | Carry on, first run easy |
| 4–7 | Easy days and shorter runs |
| 8–14 | A reduced return week |
| 15–28 | Distance rebuilt a little each week |
| 29 or more | The rest of the plan is built again from the return day |

Training during the break makes the way back quicker. Illness and injury always rest completely and come back slower, with short easy runs first.

## Entered after the fact

The first day can be in the past, and the break can already be over. Runs the runner logged stay. Sessions they didn't do come off those days, so they
never show as missed, and a weekly call that had found the week short is read as a break instead (`TrainingBreaks.Forgive`). A call that heard about pain stands.

## Rules worth knowing

- A break only ever reduces training. Missed distance is never added later, and the race never moves unless the runner asks.
- *My race date can move* is offered for a race the runner added themselves. It moves by whole weeks, and moves back if the break is cancelled.
- No reminders during a break, except on race day. No weekly review while away; a week that overlaps a break isn't judged.
- A break resets the row of strong weeks that earns extra distance or a faster goal.
- A private prescription is eased on return, never rebuilt or moved. Its weekly review waits while a break shapes the weeks ahead.
- How fit the runner was before a break comes from their own logs and uploads, never from a synced Strava run.
- The reason can be about someone's health. It stays with the runner's own plan and data export: never in logs, shared links or the calendar feed, and an assistant connected to a private plan gets the plan without its breaks.
