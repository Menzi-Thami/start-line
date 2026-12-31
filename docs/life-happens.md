# Life happens (#142)

**Where it lives:** Plan › **Change my plan** on the runner's saved plan (This week and Calendar), beside an easier rest of the week ("Week off track") and "Rebuild from today". Moving a single run, and swapping two, live on the run's own day and by drag and drop. Since 18 November 2026 the form offers Missed a run, Short on time, Travelling and Feeling unwell; "Move my long run" is done by moving the long run from its day.

| Situation | What it proposes |
|---|---|
| Missed a run | An easy run is let go: missed kilometres are never made up. A missed key session can be made up on a free day later this week with no hard run the day before or after. The missed day stays in the history as missed. |
| Short on time (20, 30, 45 or 60 minutes) | That run becomes an easy run that fits the time, at the slow end of easy pace. Hard work isn't squeezed into less time. |
| Travelling (from–until, up to two weeks) | "I can still run easy": hard sessions become easy and runs are capped at 8 km. Otherwise those days rest. |
| Not feeling well (1–7 days) | Those days rest, and the next two runs come back easy and capped at 5 km. It says not to run with a fever or chest symptoms, and to see a doctor if it doesn't settle. Never a diagnosis. |
| Move my long run | Offers the free days left this week with no hard run either side and not the day before the race. The long run moves there as written, and its old day rests. |
| Move a run (`MoveRun`, the day view's **Move run** button and drag-and-drop) | Any run left this week (not done, not the race) goes to a free day this week. Hard days side by side are allowed, with a warning. |
| Swap two runs (`SwapRuns`, dropping a run on another run's day, or **Or swap with another run** in the Move run dialog) | Two runs left this week trade days, both as written. Neither lands on or after the race, and no hard session lands on race eve. A run never overwrites or stacks on a day that already has one: a swap is the only way onto it. |

**Rules:**
- Only today and the next 13 days change.
- Past days, strength sessions and the race never change.
- Sessions already logged are left alone.

## Home asks, the runner answers

Home shows at most one card about the days gone by (`catch-up.ts`), in this order:

1. **How was Tuesday's run?** A run recorded on its own day in the last three days that the runner hasn't rated.
2. **Was this Tuesday's run?** A recorded run on a day without a planned one, within three days of an open planned run and between 0.6 and 1.5 times its distance. Both are from the last six days, so a weekday can only mean one. The closest distance wins, then the nearest day.
3. **Is everything all right?** Seven days without a run, counted from the last run or the end of the last break, with at least two planned runs open. Ill, Injured, Away and Busy open the break form with the days filled in ([plan-a-break.md](plan-a-break.md)).
4. **Did you run on Tuesday?** A long run or quality session from earlier this week with no run at all. The runner logs it, moves it to the first safe day (`MissedRun`), or lets it go (saved as skipped). Easy runs are never asked about.

Nothing changes without a tap. A match, a move and letting a run go each have an Undo on the card, which never takes back what another device said since. A rating or a tick can be edited there and removed in Plan, and a break changes on its own card and in Plan. The card only offers to move a missed run when neither day has been changed before, so its Undo puts back exactly that move. A "no" is remembered on the device. The card waits for the runner's answers to be read from the account since the app was opened, and cards 3 and 4 for imported runs too, with nothing still on its way. An answer from the card never replaces one given on another device. Cards 3 and 4 never show to someone who hasn't logged a run. A private plan never offers to make up a run.

**Matching a run to another day** (`POST /me/plans/{id}/check-ins/matches`) shows the planned session on the day it was run and ticks it with that recording, in one save. The coach, the weekly review and the totals all read the plan by day, so they see one run on one day. The day view offers the same by hand (**I ran this on another day**) for runs up to six days apart. Only a day without a planned run can take one: on a day with its own run, the runner logs what they did there and says what kind of run it was. Also refused: a day that’s already logged, the race, and a run that’s set for another day. A private prescription keeps the days its coach wrote; the day it was run only counts when its runs are compared with what was done (`SavedPlan.PrescriptionAsRun`).

**Taking the tick back is the undo**, from the card or any time later: the session returns to the day it was planned. If another run has been moved to that day since, both stay where they are and only the tick goes.

A match says what happened, so it isn’t a change of plan. It’s kept apart from them (`SavedPlan.RanElsewhere`) and laid over the finished plan last (`RunOnAnotherDay.Lay`), so a restore, a break or a rebuilt plan can’t lose the run, double it or move another one. If the plan later puts a run back on that day, the one that was done has the day and the other isn’t shown. A private coach’s open suggestion for a later week still stands.

## Preview, apply, undo

1. **Preview** (`POST /me/plans/{id}/life-happens/preview`) shows the changes and the plan as it would be. Nothing is saved.
2. **Apply** (`.../life-happens/apply`) takes the preview's token and applies exactly that. A plan or check-in that changed since gives 409, and the runner previews again.
3. **Undo / Restore** (`POST /me/plans/{id}/adjustments/restore` `{ dates }`) puts upcoming days back as the plan first wrote them. A move is undone whole from either end, even when one end has gone by: a run whose new day passed without it goes back to its first day, and one whose first day has passed shows there as missed. A move that's over isn't touched. If another run has moved to a day in that move since, it goes back as well, so a restore never loses a run.
4. **History.** Changed days ahead are listed with a Restore button. Every change keeps the original prescription in `SavedPlan.Adjustments`.

## Model

`SessionRevision` gains an optional `MovedFrom`. The session planned that day is run on `Date` instead, as written. A move from a future day is two revisions: rest on the old day, and the session on the new one. A missed day in the past keeps its history and is only made up. Adjustments are stored as JSON, so there's no migration.

`MovedFrom` is always the day the plan **wrote** the session on, so a run can be rescheduled again: moving a moved run replaces its earlier move (one copy, its written day still rests), and moving it back to its written day cancels the move and that day's rest. A swap is four revisions: rest on both days, and each session on the other's day; swapping back leaves no adjustments at all. `SavedPlan.MergeAdjustments` applies these rules for both the preview and the apply, so the preview is exactly what's saved. Restore undoes a move or swap whole, back to the plan as first written.

**A change to a day belongs to the run that's there.** When that run moved in, `MergeAdjustments` keeps the change on its move: one revision says where it's run and what it has become (`EasyKm`, its paces and `Type`, or no `EasyKm` for rest). This covers a short day, travel, being unwell, an easier rest of the week and an exact change. The change stays with the run when it moves again, swaps, or goes back to its written day. A run shortened before its first move keeps that too. The rest a run leaves behind belongs to that run, never to one that arrives later. Restoring the day undoes the move and the change together. A preview's changes still name only the day.

Changes saved to a moved run before this rule were kept apart from the move and had no effect. They still have none, so no day already run is rewritten. Making the change again applies it.

## Tests

| Layer | File |
|---|---|
| Domain | `tests/StartLine.Domain.Tests/Plans/LifeHappensTests.cs` (spacing, moves, short, unwell, travel, restore), `RunOnAnotherDayTests.cs` (runs done on another day) |
| Integration | `tests/StartLine.Integration.Tests/LifeHappensTests.cs` (preview, stale token, apply, restore, privacy) |
| Integration | `tests/StartLine.Integration.Tests/MatchRunTests.cs` (match, undo, a break or a rebuild afterwards, refusals) |
| Client | `client/src/features/plan/LifeHappens.test.tsx`, `client/src/features/runner-home/catch-up.test.tsx` |
| Playwright | `client/e2e/life-happens.spec.ts` (screenshots in `docs/qa/142`) |
