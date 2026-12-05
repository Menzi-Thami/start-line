# Notification workout summary acceptance

Morning reminders and weekly personal-coach notifications identify the current local day's workout. This is the owner's requested change from generic private-plan wording. Private notifications include a fixed workout-kind label and the planned distance in the runner's units; original prescription titles, notes, instructions, paces, other days and coaching evidence remain inside the authenticated app.

Examples from synthetic fixtures:

| Message | Title | Body begins |
| --- | --- | --- |
| Morning private long run | Today: Long run · 6 km | Open Taperday for the full workout. |
| Morning private easy run | Today: Easy run · 6 km | Open Taperday for the full workout. |
| Weekly coach review | Your coach's week is ready | Today: Easy run · 6 km. See what last week showed… |
| Weekly coach review in miles | Your coach's week is ready | Today: Easy run · 3.7 mi. See what last week showed… |
| Morning strength-only day | Today: Strength | No run scheduled today. |
| Morning rest day | Recovery day | No run scheduled today. |

The generated-plan Monday summary puts today's session before the week context so a small notification does not hide it at the end. Existing run-day-only, Daily, WeekAhead, quiet-hour, expiry and device-claim rules continue to decide whether a message is sent.

## Risk and sequence coverage

| Scenario | Expected result | Coverage |
| --- | --- | --- |
| Private run, race, rest and gym | Appropriate workout kind; no invented run; distance only for running | Domain ReminderTests, SQL reminder and coach-review tests |
| Source title, notes, paces and instructions contain private text | None of that text is copied to the limited summary | Domain and SQL tests with synthetic confidential text |
| Local day differs from UTC | Actual profile-local day determines the workout | UTC+14 morning test; Johannesburg deferred coach-review test |
| Quiet hours cross midnight | Coach review is described using the delivery day's current plan | Queue Monday, defer into local Tuesday, then flush |
| Units change after enqueue | Delivery uses the current profile units | Coach-review queue → units edit → delayed flush |
| Existing run moved before its due day | The moved date is reminded; the old date does not send a stale run | Persisted private-run move → reminder passes on both dates |
| Repeated or concurrent delivery passes | One accepted message per existing device event | Repeated morning passes; concurrent coach flushes and requeue |
| Archived plan or another owner's plan | No review notification from the stale/foreign subject | SQL queue → archive/foreign subject → flush |
| Plan ended or summary unavailable | Review remains available without inventing a current workout | Out-of-plan SQL test; typed plan-build fallback |
| Monday week summary | Today's run, or no run, is the first line | Domain and SQL Monday tests |

All data is synthetic. Push sends use the fake sender; SQL uses a disposable loopback database. These tests verify the payload and delivery rules, not a physical phone banner. The owner's report establishes that existing production notifications arrive; it does not establish the new payload on a deployed revision.

Full local checks, exact tested revision, GitHub checks and any staging/production deployment result are recorded in the pull request. PR #356's weekly-coach reliability review remains separate from this notification wording change.
