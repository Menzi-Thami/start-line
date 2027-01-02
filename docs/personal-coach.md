# Personal coach (one runner, off by default)

A weekly coach for **one** runner's private prescription plan, built from that runner's own watch data. It is the
owner's own coach: switched on in App Service settings for one runner ID, and invisible to everyone else (the API answers
404, Home shows nothing, the worker does nothing). The weekly Garmin review is decided by rules. An optional AI provider
can be asked to design the week (see [Weekly plans](#weekly-plans-coordinated-recommendations)) only when the owner has
configured a key and given assistant consent; its answer is checked by the same rules and never written without the owner's
acceptance. The separately enabled [private coaching pilot](private-coach-pilot.md) can expose bounded external MCP tools;
it does not change how Garmin data is fetched.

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

Every Sunday evening (from 22:00 in the runner's own time zone) `PersonalCoachWorker` asks `PersonalCoachRunner` to
review the training week that is ending and prepare the next one. On Sunday it waits until the week's last planned run
has synced, so a run that isn't in yet is never read as missed; Monday 00:00–11:59 catches up whatever Sunday couldn't.

1. Reads the runner's runs (with their samples), resting heart rate, HRV status and sleep for that week and the four
   before it, from Garmin's Personal API with the runner's own personal key (`GarminPersonalApi`). The configured private owner with weekly plans enabled keeps summaries and splits from readable originals for the reviewed week after review succeeds. The importer applies heart-rate consent, matches the active plan and replaces duplicate Strava cache entries without copying their metrics. Raw files, GPS routes and prior lookback weeks are not archived. Diagnostics do not save activities. A missing or failed file can be uploaded manually. Deleting a saved run removes it from Taperday. It also reads the week's check-ins for the plan (effort and pain only).
2. Scores the week (`Domain/Coaching/PersonalCoach.cs`, every threshold a named constant with a test in
   `PersonalCoachTests`):
   - each planned run done (a run a day early or late counts, two days for easy runs), over-distance flagged;
   - easy runs kept under the easy heart-rate cap (76.5% of max, long runs 5 beats more), more than 20% above it flagged;
   - quality sessions: minutes at the work pace or faster for steps with an explicit pace band, under 60% flagged only when every matched run has a complete pace trace and at least the planned work duration is observable. Effort-only distance steps have no work-pace win or miss. Missing starts, tails or stretches leave pace unassessed. A paused watch, where time passes and the distance hardly moves, isn't a missing stretch. With pauses, only a clear answer counts: work was held if the rest inside it, jogged or paused, went over the plan by no more than a tenth of the work, and fell short if it would have even with every paused second at pace. Anything between stays unassessed, and reps aren't read one by one; distance still counts toward completion. Completeness is checked against the run summary, with a 10-second maximum sample gap and 20-metre endpoint tolerance, without claiming exact repetition alignment;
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
   On Sunday evening it's sent straight away, even during quiet hours: the runner is waiting for it. A review finished
   after midnight waits for quiet hours to end, like every other notification.

**When the runner changes plans**, each day is compared with the plan that was current when that day's first run started
(`PlanHistory`): its sessions, and the check-ins logged on it. A plan counts from when it was saved until it was archived. The
review then says the plan changed, and a week shared by two plans never earns quicker paces on the new one. Reviews
themselves still belong to one plan: an earlier plan's reviews aren't shown or counted towards this plan's progress.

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

## Weekly plans (coordinated recommendations)

With `PersonalCoach__WeeklyPlans` on, the Sunday review replaces the single change with one coordinated recommendation for
the coming week (`WeeklyPlanner`, `WeeklyProposalRules`, `Features/PersonalCoach/WeeklyPlanEngine.cs`):

- **Three reads** (`WeeklyAssessments`): speed (work pace held across recent quality sessions, latest time trial),
  endurance (recorded weekly km, longest run in 30 days, pace-to-heart-rate drift on the longest run when its trace allows;
  an older peak is shown, never used as the starting point; see below), recovery (pain stops progression; load, resting heart rate,
  HRV, sleep and harder-than-planned efforts strain it; too few readings is unknown). Fuelling is not part of the
  weekly coach.
- **Leg days** (`GymAdaptation`): a hard lower-body session (full load, effort 7 or more) within two days before an
  interval, tempo or long run gives way before the run does. It moves to the nearest day that week without gym, clear of
  demanding runs and not next to another leg day. With no such day it gets lighter where it is: about 60% of its sets and
  time, effort 5 at most, and at least 2 sets and 15 minutes. In a recovery week every leg day gets lighter.
  - It reads the days gym and runs are really on, moves included, and a finished session by how hard it felt.
  - It never touches upper body, a finished session, today or the past, and never changes the day of a session the runner
    moved. Nothing is ever harder, longer or heavier.
  - Hard legs already done can't be moved, so the run close behind them becomes easy, as before.
  - The shared plan guard (`EnsureOnlyFutureChanged`) still protects gym everywhere else. Accepting a week goes through its
    own narrow check (`EnsureWeeklyPlanChange`), which allows only the gym sessions the recommendation names.
  - There is one suggestion a week. When no run changes and the review already suggests paces or a goal, that stays and the
    leg day becomes a note.
  - Strength sessions the watch recorded (day and length only) give one note when a leg day ran far past the plan.
- **Durability** (`WatchDurability`) asks as much as the Standard coach's `Durability`, in the runs the review reads
  (five weeks). *Durable* takes two finished long runs, one of 60% of the race (about 25 km for a marathon), and the last
  two holding together. *Fading* is two of the last three falling apart, or the longest easy one doing so.
  - Only long runs count. Tempo, interval and 4x4 sessions never do: the plan says which is which, and on days it doesn't
    cover, a run needs 75 minutes and no more than 10% of it at tempo pace or quicker.
  - An easy long run falls apart with more than 5% heart-rate drift, or more than 5% slower late on.
  - A fast finish, progression or race-pace long run is judged by its planned stretches instead, each found within 500 m of
    where the plan puts it. Missing the last one's pace, or slowing through it, by more than 5% is falling apart. A smaller
    miss, a stretch that was never reached, or steps by feel prove nothing either way.
  - Walking over 10% of the time falls apart when there's half as much again in the second half. An even run-walk doesn't,
    but doesn't show durability. Walks of a minute or less and steep climbs (6%) are left out. The recording can't say why
    someone walked.
  - Any long run that felt 2 points harder than planned falls apart. A missing or partial trace never shows durability.

  Fading still pauses increases, and marathon-pace blocks as a new format now wait for *Durable*.
- **Rules proposal**: ease when recovery is strained or stopped (lighter easy and long running, a quality session made
  easy on pain). Grow after progressing reviews for both immediately preceding calendar weeks (exactly one per week;
  a hold, easing, missing week or duplicate does not qualify): the long run by up to 2 km, never past the
  recent longest + 2 km, plus one easy km, within 10% of recent weekly running; or, with distance held, a new long-run
  format (easy, progression, marathon-pace blocks, fast finish, dress rehearsal about three weeks out). Never two quality
  long runs on consecutive weekends, never more volume and more intensity together, nothing added in the last 21 days or
  when evidence is missing.
- **Repeat sets**. The weekly rules compare matching interval or threshold work in the previous two Garmin reviews.
  A measured fade or shortfall can extend timed recoveries by up to 30 seconds (four minutes maximum). Repeated misses
  or strained recovery can also remove one repetition. Pain and illness keep the existing easy replacement.
  Two progressing weeks with complete, repeatable sets can earn one extra short rep in sets of eight or more,
  or 15 seconds less rest when the watch supports it. Never both. The planned distance cannot increase, at least
  1 km of distance-based cool-down remains when shortened, and added intensity stops inside six weeks.
  Only a warm-up, one matching repeat block and a cool-down qualify. No automatic acceptance or rescheduling.
  A measured proposal takes priority over the optional advisor. Direct Garmin files already enter pace review as
  uploads after a successful weekly import. Cached Strava evidence can show a temporary comparison only.
- **The block around next week** (`TrainingBlock`): the last four weeks as run, and the next four as written. A week with no
  recorded running is unknown, and then nothing here applies.
  - When next week is written more than 20% above the biggest of those four, its easy and long runs get shorter, by 15% at
    most. Hard sessions and the strong finish of a long run keep their length.
  - After three building weeks without a lighter one, and none written for next week or the week after, next week gets
    lighter. It counts what was run, so a lighter week that was missed or moved still comes.
  - When a later week is out of reach of 10% a week from here, the review says so in one line.
  - It edits next week only, and nothing inside the taper. Later weeks are looked at again each Sunday.
- **What holds the runner back** (`PrivateWeekFocus.Limiter`, `LimiterWorkouts`): two weeks of work slower than its pace name
  tempo (in one piece or in reps) or intervals; late fading in long runs names endurance. When the repeat rules above have
  nothing to say, the next session of that kind gets one easier change at the same distance: 30 seconds more rest, or
  3 s/km slower when there are no timed rests. For endurance, a plain easy long run starts in the slower half of its own
  pace range for the first third. A long run with a strong finish is left as it is. Nothing else changes that week, and two
  different problems at once only hold. `WeeklySpeed.IsEasier` is what lets such a change through in a held week: no work
  step longer or quicker, no rest shorter, no more reps, no higher effort.
  The same kind of session falling short two weeks running is that session's problem, so on its own it no longer makes the
  whole week lighter. Tempo and intervals both falling short still does. Easier paces after a slow time trial come before
  any of this unless recovery asks for an easier week, because a trial is only reviewed once.
- **Goal outlook**: the saved goal, an estimated range, confidence and a test pace stay separate. A test pace is a
  workout; nothing rewrites the goal. Missing qualifying sessions (a 10 km trial and a 24 km marathon-pace long run before
  the assessment deadline, 28 days before the race) are listed as gaps.
- **Benchmark scheduling**: when one of those is missing, recovery is good and nothing is on hold, the next week's
  recommendation schedules it in place of an existing session: a quality run of 12 km or more becomes a 10 km time trial
  (`timeTrial: true`, same total distance), or a long run of 24 km or more gets marathon-pace blocks (at least 30 minutes
  at marathon pace). Missed or not, it's only ever a suggestion. With both done and nothing else to change, the existing
  faster-goal check (5 minutes quicker, `MarathonGoal`) is offered as its own suggestion.
- **Optional provider**: with `PersonalCoach__OpenAIKey`, `PersonalCoach__OpenAIModel`, the private coach pilot on for the
  same runner and the owner's assistant consent (Plan → Private coach controls), `WeeklyPlanAdvisor` asks the OpenAI Responses API for a candidate week using
  strict structured output, `store: false`, 600 output tokens and a 30 s timeout, with no tools. It receives numbers and
  categories only, with per-request references instead of IDs; never names, email, IDs, routes, raw traces, free text or
  Strava data. Its candidate goes through the same operations and rules; a refusal, timeout, 429, malformed answer,
  unknown reference or rule failure drops it whole, and the rules proposal stands. Consent is checked again before saving.
  Only a reason code is logged (`Weekly plan for the week after …: outcome …`). A ChatGPT subscription or MCP sign-in does
  not provide API access: the key must be an OpenAI API key.
- **Accept**: Home shows the week before and after, the outlook, and **Accept changes** / **Keep current plan**. Read and
  accept run the same check (plan version, every edited session unchanged, future and not logged, pain since the review
  blocks increases), so a stale recommendation shows as needing review and accepting it returns 409 without writing.
  Accept writes every edit in one revision (`SavedPlan.ReviseByWeeklyPlan`); a double tap is the same answer. Plan,
  calendar feed and .FIT downloads read the same prescription, so they change together.
- **Undo**: `POST /me/personal-coach/changes/{weekStart}/undo` puts back every session the recommendation changed,
  while all of them are still ahead, unlogged and unchanged since. Gym that was finished, moved again or whose
  day has come (the old day or the new one) stays as it is and the runs still go back. In the same way, a gym change
  whose day has come drops out of a recommendation that is still waiting, rather than hold back its runs.
- **One verdict everywhere**: the private coach pilot's context (Plan and the MCP `get_coaching_context` tool) carries
  `weeklyCoach`: the latest verdict, the recommendation's status, weekly km before and after, the goal outlook, whether a
  trial or qualifying long run is still needed, and `increasesPaused`. While increases are paused (an easing review, a
  recommendation checked under a hold, or new pain, illness, heavy soreness, cramps or a harder-than-planned run), pilot
  and MCP previews that would make paces quicker are refused with `weekly_coach_hold`; easing stays allowed.
- **Coach status** (owner only, Home): which parts are on (weekly coach, weekly plans, Garmin, AI provider and model,
  pilot, consent), the last review and its reason code, the last AI-designed week, and whether the AI will run next time.
  **Check AI now** sends one made-up week with none of the runner's data and reports the provider's reason code;
  **Check Garmin now** reads the last seven days. Neither stores anything. Reasons are specific: `no_credit` (OpenAI answered
  429 with `insufficient_quota`: add credit in OpenAI billing), `key_refused` (401/403: make and store a new key),
  `model_unavailable`, `rate_limited` (a real rate limit), `outage` (5xx or no answer: the provider's side, try later),
  `timeout`, `rejected`. Only the provider's error code and type are read; its message is never logged or shown. Endpoints: `GET /me/personal-coach/status`,
  `POST /me/personal-coach/status/check-ai`, `POST /me/personal-coach/status/check-garmin`.

- **Rep by rep**: interval and tempo sessions with two or more work reps are read from one complete recording: reps found,
  pace spread, fade and recoveries (`RepAnalysis`). Uneven reps hold speed progression; even reps count as a win.
- **Recovery answers**: the owner's post-run form also asks, optionally, about leg soreness, illness and cramps. Illness
  stops progression and quality like pain does; heavy soreness and cramps hold it. Cramps are never read as a salt problem.
- **After a run**: the card shows provisional feedback on the latest check-in of the last three days, from the runner's own
  answers and an uploaded recording if linked (never Strava, no Garmin call on page load). It refreshes when a check-in changes.
- **Watch copies**: downloading a private run as .FIT is recorded in `WatchExports` (apart from the plan, so a download never
  makes a recommendation stale). A recommendation names edited runs already on the watch, and an accepted change says which
  watch copies are now old. A run the runner moved counts on its new day. Undoing a week makes its downloads old again.

Turning `PersonalCoach__WeeklyPlans` off is the kill switch: the next review goes back to the single-change review.
A pending weekly recommendation stays visible but can only be accepted while it still validates; nothing is ever written
without acceptance.

## Switching it on (production only)

App Service settings on the production API (never in the repository):

| Setting | Value |
|---|---|
| `PersonalCoach__Enabled` | `true` |
| `PersonalCoach__RunnerId` | the runner's Taperday ID (Runners.Id) |
| `PersonalCoach__GarminApiKey` | the runner's Garmin Connect Personal API key (Garmin Connect, Settings, Personal API token): a secret |
| `PersonalCoach__MaxHeartRate` | optional, used when the runner hasn't set one in Taperday |
| `PersonalCoach__WeeklyPlans` | optional, `true` for the coordinated weekly recommendation; off by default |
| `PersonalCoach__OpenAIKey`, `PersonalCoach__OpenAIModel` | optional OpenAI API key (a secret; the owner sets it, never in chat or the repo) and a model that supports strict JSON schema output |

The runner also needs private plans turned on (`Runners.PrivatePrescriptionsEnabled`) and a current private plan.
Garmin personal keys expire (30 days to a year): make a new one and replace the setting before it does. Garmin's Personal
API only accepts TLS 1.3. To switch the coach off, set `PersonalCoach__Enabled` to `false` or remove the settings.
Staging has none of these settings, so the coach never runs there.

### Free AI: Gemini

`GeminiWeeklyPlanAdvisor` sends the same numeric request to Google's Gemini API (`generateContent`, JSON schema answer,
key in the `x-goog-api-key` header, never the URL), with the same parsing and the same domain rules. Gemini's free tier
works; on it, Google may use requests to improve its products, which is why the request only holds numbers and
categories. Settings: `PersonalCoach__GeminiKey` (a secret, from aistudio.google.com/api-keys), optional
`PersonalCoach__GeminiModel` (default `gemini-3.5-flash-lite`, a free-tier model), and `PersonalCoach__AiProvider`
(`Gemini` or `OpenAI`; empty picks Gemini when its key is set). Gemini reasons add `verification_required` (Google asks
for account verification in AI Studio), `payment_required` (402: the key's project is billed with no credit, so the free
tier isn't used; make the key in a project without billing) and treat 429 as the free daily allowance being used up.

### Activating the AI in production

1. The owner creates an OpenAI API key (billing on; a ChatGPT subscription doesn't include API use) and stores it as
   `PersonalCoach__OpenAIKey` on the production App Service, without pasting it anywhere else.
2. Set `PersonalCoach__OpenAIModel` (a model with strict JSON schema output) and `PersonalCoach__WeeklyPlans=true`.
3. In Taperday: Plan → Private coach controls → allow assistant access.
4. Home → Coach status: everything on, **Check AI now** says Working, **Check Garmin now** says Working.
5. The next Sunday review records `provider_used` (or a fallback reason) in Coach status and in Application Insights
   (`Weekly plan for the week after …: outcome …`).

Cost: one small request a week plus any manual checks. Turning `PersonalCoach__WeeklyPlans` off, or removing the key,
stops all provider calls.
