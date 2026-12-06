# Personal coach (one runner, off by default)

A weekly coach for **one** runner's private prescription plan, built from that runner's own watch data. It is the
owner's own coach: switched on in App Service settings for one runner ID, and invisible to everyone else (the API answers
404, Home shows nothing, the worker does nothing). It uses rules only: no AI service, no MCP, no cost.

## What it does

Every Monday morning (06:00–11:59 in the runner's own time zone) `PersonalCoachWorker` asks `PersonalCoachRunner` to
review the week just gone:

1. Reads the runner's runs (with their samples), resting heart rate, HRV status and sleep for that week and the four
   before it, from Garmin's Personal API with the runner's own personal key (`GarminPersonalApi`). Nothing from Garmin is
   stored: run files are read and dropped.
2. Scores the week (`Domain/Coaching/PersonalCoach.cs`, every threshold a named constant with a test in
   `PersonalCoachTests`):
   - each planned run done (a run a day early or late counts, two days for easy runs), over-distance flagged;
   - easy runs kept under the easy heart-rate cap (76.5% of max, long runs 5 beats more), more than 20% above it flagged;
   - quality sessions: minutes at the work pace or faster for steps with an explicit pace band, under 60% flagged only when every matched run has a complete pace trace and at least the planned work duration is observable. Effort-only distance steps have no work-pace win or miss. Missing starts, tails or gaps leave pace unassessed; distance still counts toward completion. Completeness is checked against the run summary, with a 10-second maximum sample gap and 20-metre endpoint tolerance, without claiming exact repetition alignment;
   - training load this week against the four weeks before (Garmin's per-run training load);
   - recovery: resting heart rate against the four weeks before, nights with HRV out of range, average sleep;
   - a time trial (a session titled "time trial") gives a VDOT, new paces and a predicted flat half.
3. Decides **ease**, **hold** or **progress**: ease when two reasons agree, or one repeats from the week before.
4. Makes **at most one small change** to the current plan, in place (`PrescriptionRevision`, `SavedPlan.ReviseByCoach`):
   - ease: this week's easy and long runs 15% shorter (`LightestWeek`), or with three reasons, one quality session
     becomes an easy run;
   - time trial: Tempo, Interval and Race pace bands move by at most 8 s/km (and the words that quote them follow).
   Never inside the last 14 days before the race, never on a day the runner already changed, never on gym, never more
   volume than planned. Only sessions after today change; ids, dates, ticks, check-ins and gym completions stay. A
   change the plan's own validation refuses is not made (the review still goes out, saying nothing changed).
5. Keeps the review (`PersonalCoachWeek`, one row per runner and week, claimed first so it runs once) and each change
   with the sessions it replaced (`SavedPlan.PrescriptionChanges`). Both are in the account export and go with the account.
6. Queues a push (`NotificationKind.CoachReview`): "Your coach's week is ready", beginning with the current local day's
   workout kind and planned distance. Original workout text, paces, wider schedule and coaching evidence stay in the app.
   The summary is resolved at delivery, so a quiet-hours delay uses that day's session and the runner's current units.
   Home shows the review in "Your coach's week" (`GET /api/v1/me/personal-coach`).

If Garmin is unreachable the week is retried every 15 minutes the same morning, up to four times; the plan is untouched.
Provider request timeouts are retryable when shutdown has not been requested. Actual caller or host shutdown cancellation
still propagates. Notification timeouts after the review is saved keep the completed review and plan change intact.
If just one original activity file is unavailable, the run still counts from its Garmin summary, without pace or heart-rate
assessment for the missing samples. The rest of the week is still reviewed.

An abandoned review can be reclaimed after 30 minutes during the Monday window. Only the current attempt may save
a decision. The review and any plan change are saved together before the notification is queued. On a later Monday
pass, a completed review can retry queuing a missing push without rereading Garmin or revising the plan again.

This coach is the one exception to "the coach's calls use check-ins and uploads only": it is the owner's own coach, on
the owner's own Garmin data, switched on by the owner. The rules-only weekly coach for every other runner is unchanged.

## Switching it on (production only)

App Service settings on the production API (never in the repository):

| Setting | Value |
|---|---|
| `PersonalCoach__Enabled` | `true` |
| `PersonalCoach__RunnerId` | the runner's Taperday ID (Runners.Id) |
| `PersonalCoach__GarminApiKey` | the runner's Garmin Connect Personal API key (Garmin Connect, Settings, Personal API token): a secret |
| `PersonalCoach__MaxHeartRate` | optional, used when the runner hasn't set one in Taperday |

The runner also needs private plans turned on (`Runners.PrivatePrescriptionsEnabled`) and a current private plan.
Garmin personal keys expire (30 days to a year): make a new one and replace the setting before it does. Garmin's Personal
API only accepts TLS 1.3. To switch the coach off, set `PersonalCoach__Enabled` to `false` or remove the settings.
Staging has none of these settings, so the coach never runs there.
