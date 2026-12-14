# Home recording and empty training outlook

Synthetic fixtures only. No production account or provider was used.

## Cause and scope

A quick rating saves an own Done without provider metrics or an activity ID. The server then removed its computed
Strava association, and Home hid the live recording. A display-only `Recorded` state now retains that qualified
association while available, without another completion or a saved source link. The offline check-in remains own answers
only. The separate outlook was correctly empty with no qualifying hard elapsed-time evidence, but its generic copy did
not explain the race-distance requirement or offer a direct way into Plan's evidence form.

## Sequence matrix

| Risk | Evidence |
| --- | --- |
| Rating → live metrics → navigation → reload → edit → source expiry | Actual Home/hooks in `post-run-rating.spec.ts`; no imported values/ID in save payload; expiry retains own Done/rating |
| Failed save → retained choice and recording → retry | Browser sequence in `post-run-rating.spec.ts`; one persisted own answer and no plan apply |
| Own skip/changed outcome/manual numbers/explicit missing link/ambiguity/additional run | `today-recording.test.ts`, domain matcher suite and SQL Strava completion journeys |
| Account change on the same plan id | Hook test hides the prior account's associations immediately |
| API persistence → expiry/disconnect → own completion survives once | SQL-backed `StravaCompletionTests`; checks no ID/distance/duration copied |
| Empty marathon outlook → specific requirement → keyboard open evidence form | Domain guidance tests, panel test and both-theme browser journey |
| Short result saved without a forecast | Panel test keeps honest insufficient-evidence state and performs no Apply |
| Review/preview → failed Apply/retry, Keep, undo, consent cannot apply | Existing private-coach and post-run-rating sequences retained |
| 320/390/820/1440 widths; both themes; reduced motion; scoped Axe | Private-coach empty-outlook browser cases; images in Playwright artifacts |

## Verification

See PR #379 for the final tested commit, full-check results and deployment status. The initial full run caught eight unpinned sign-in fixture assertions after their fixed race date passed; those active-training tests now pin Date to their intended training day.

## Limits

Local synthetic tests do not prove physical phone delivery or live Strava linking for a specific runner. An actual
marathon estimate still needs eligible pilot evidence; this does not manufacture a forecast or alter training to get one.
Production release needs explicit owner approval. The independent notification repair is already staged in PR #378.
