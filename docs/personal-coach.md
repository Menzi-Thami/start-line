# Personal coach (one runner, off by default)

A weekly coach for **one** runner's private prescription plan, built from that runner's own watch data. It is the
owner's own coach: switched on in App Service settings for one runner ID, and invisible to everyone else (the API answers
404, Home shows nothing, the worker does nothing). This weekly Garmin review uses rules only and makes no AI-provider calls.
The separately enabled [private coaching pilot](private-coach-pilot.md) can expose bounded external MCP tools; it does
not change how Garmin data is fetched or introduce an AI service.

## Reading a weekly review

The card names the Monday–Sunday dates it reviewed. Its recorded distance includes all Garmin runs in that calendar
week; its matched-session count includes only the current private plan's scheduled runs. A plan starting partway
through the week explains that partial coverage. Check-ins and Strava completion markers are separate sources, so a
missing Garmin match needs confirmation rather than being presented as a missed run.
A matched same-day recording can be shorter than the prescription: the card counts it as matched and shows its actual
distance separately. The existing completion threshold remains a separate coaching measure; it is not a match count.

Same-day recordings remain attached to their scheduled day. A nearby-day recording can match only when it is inside
the plan, has 60–150% of the planned distance and is the sole compatible candidate. Earlier, short, disproportionately
long or ambiguous runs cannot supply the planned workout's heart-rate or pace feedback. Missing distance with sample
data is reported as incomplete evidence. Heart-rate caps are estimated effort guides, alongside perceived effort.

The read path rechecks unsupported matches in older saved reviews and removes relative workout-title prefixes such
as “Today”. It does not rewrite stored reviews, recordings, check-ins or plan changes. A replaced or archived plan's
review is not shown as the current plan's review. Synthetic domain, API persistence and browser cases cover these
boundaries; none of those tests inspects the production owner's Garmin account.

## What it does

Every Sunday evening (from 21:00 in the runner's own time zone) `PersonalCoachWorker` asks `PersonalCoachRunner` to
review the training week that is ending and prepare the next one. On Sunday it waits until the week's last planned run
has synced, so a run that isn't in yet is never read as missed; Monday 00:00–11:59 catches up whatever Sunday couldn't.

1. Reads the runner's runs (with their samples), resting heart rate, HRV status and sleep for that week and the four
   before it, from Garmin's Personal API with the runner's own personal key (`GarminPersonalApi`). Nothing from Garmin is
   stored: run files are read and dropped. It also reads the week's check-ins for the plan (effort and pain only).
2. Scores the week (`Domain/Coaching/PersonalCoach.cs`, every threshold a named constant with a test in
   `PersonalCoachTests`):
   - each planned run done (a run a day early or late counts, two days for easy runs), over-distance flagged;
   - easy runs kept under the easy heart-rate cap (76.5% of max, long runs 5 beats more), more than 20% above it flagged;
   - quality sessions: minutes at the work pace or faster for steps with an explicit pace band, under 60% flagged only when every matched run has a complete pace trace and at least the planned work duration is observable. Effort-only distance steps have no work-pace win or miss. Missing starts, tails or gaps leave pace unassessed; distance still counts toward completion. Completeness is checked against the run summary, with a 10-second maximum sample gap and 20-metre endpoint tolerance, without claiming exact repetition alignment;
   - training load this week against the four weeks before (Garmin's per-run training load);
   - recovery: resting heart rate against the four weeks before, nights with HRV out of range, average sleep;
   - check-ins, which are optional and only add to the watch: reported pain (it changed or stopped the run) is a reason
     to ease on its own; "felt harder" (2+ RPE above target) is shown even when pace was met or watch evidence is unavailable. One such
     day holds progression; two distinct days contribute an easing reason, alongside the existing recovery/repeated-week rules; "felt easier" (2+ below) on on-pace work counts as a win.
     A missing check-in is unknown, never a failure;
   - a time trial (a session titled "time trial") gives a VDOT, new paces and a predicted time for the plan's own race.
3. Decides **ease**, **hold** or **progress**: ease when pain is reported, two reasons agree, or one repeats from the week before.
4. **Suggests at most one small change for the coming week.** It never changes the plan itself:
   - ease: next week's easy and long runs 15% shorter (`LightestWeek`), or with pain or three reasons, one quality
     session becomes an easy run;
   - time trial: Tempo, Interval and Race pace bands move by at most 8 s/km;
   - progress: after two good weeks running with the work on pace (or one, when on-pace work was rated easier than
     planned), work paces 3 s/km quicker (`ProgressPaceStep`), never two weeks in a row. High effort or reported pain blocks
   faster recommendations even when a time trial suggests faster paces. Distances stay as written.
   Never for a week inside the last 14 days before the race, never on a day the runner already changed, never on gym,
   never more volume than planned.
5. Keeps the review with its suggestion (`PersonalCoachWeek`, one row per runner and week, claimed first so it runs once).
6. Queues a push (`NotificationKind.CoachReview`): "Your coach's week is ready", beginning with the current local day's
   workout kind and planned distance. Original workout text, paces, wider schedule and coaching evidence stay in the app.
   Home shows the review and its suggestion in "Your coach's week" (`GET /api/v1/me/personal-coach`).

If newer effort or pain feedback contradicts a pending faster-pace suggestion, its current display becomes **Review
needed** and **Accept change** is withdrawn. **Keep my plan** remains available. The accept endpoint repeats this
check, including feedback saved after the card loaded, and returns a conflict without changing or consuming the
suggestion. Corrected feedback can restore eligibility. Read projections never rewrite the saved review or plan.

The runner answers on Home with **Accept change** or **Keep my plan**
(`POST /api/v1/me/personal-coach/suggestions/{weekStart}/accept|decline`). Accepting makes the change then, in place
(`PrescriptionRevision`, `SavedPlan.ReviseByCoach`): only sessions after today change; ids, dates, ticks, check-ins and
gym completions stay, and a change the plan's own validation refuses is not made. A suggestion is answered once, and
one left unanswered lapses when its week ends. Accepted changes are kept with the sessions they replaced
(`SavedPlan.PrescriptionChanges`). Reviews and changes are in the account export and go with the account.

If Garmin is unreachable the week is retried every 15 minutes within the window, up to four times; the plan is untouched.
Provider request timeouts are retryable when shutdown has not been requested. Actual caller or host shutdown cancellation
still propagates. Notification timeouts after the review is saved keep the completed review intact.
If just one original activity file is unavailable, the run still counts from its Garmin summary, without pace or heart-rate
assessment for the missing samples. The rest of the week is still reviewed.

An abandoned review can be reclaimed after 30 minutes within the window. Only the current attempt may save a review.
A later pass can retry queuing a missing push for a completed review without rereading Garmin.

This coach is the one exception to "the coach's calls use check-ins and uploads only": it is the owner's own coach, on
the owner's own Garmin data, switched on by the owner. The rules-only weekly coach for every other runner is unchanged.

## When the private coaching pilot is enabled

The weekly review no longer hands a change to the pilot's automatic easing: whatever the pilot consent says, the weekly
review only suggests. The pilot's assistant tools (preview, owner-reviewed apply) are unchanged.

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
