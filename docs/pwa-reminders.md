# Daily PWA reminders

Reminders are opt-in for each device in Account. New devices default to **06:00 in the runner's profile time zone**, including recovery and strength days. Existing devices keep their chosen time and run-day-only preference; opt into the new setting in Account. The optional Monday summary remains available. Reminders run only between the current plan's start and race date.

Morning reminders identify the day's run. Private plans use a short title such as **Today: Long run · 12 km**, with the full workout kept inside Taperday. Only the public workout kind and planned distance are included: original private titles, notes, instructions, paces and other days are not pushed. Strength-only and recovery days are identified without inventing a run. Distances use the runner's chosen units. Monday summaries put today's session first so it is visible before the week context on a small notification.

Weekly personal-coach notifications also begin with the current local day's workout kind and distance, followed by the invitation to open the review. The day and units are resolved when the queued notification is delivered, including after quiet hours. The coaching verdict, recovery signals, recorded run metrics and private workout text remain inside the app. Existing ownership, active-plan, delivery-window and per-device deduplication checks still apply.

Recent Strava activities receive one **Nice work — run finished!** notification per actual run, including rest-day runs and substitutions. Tapping opens the actual run. It never completes the prescribed workout automatically. Every opted-in device's unique event is persisted before the activity is marked as offered, so a failed queue write can be recovered on a later offer. Per-device delivery claims prevent repeated webhook/update/refresh notifications and concurrent duplicate sends. An unreadable device connection is retained for explicit repair and does not stop other queued devices. Already claimed sends are not replayed. Each different run can be congratulated. Runs over two days old and future-dated activities are quiet. The marker belongs to the cached activity and disappears with it. Default messages contain no run metrics; the existing `Push__IncludeRunData` boundary remains in force.

## Choose updates and quiet hours

Account → Notifications has separate per-device choices for:

- Congratulations when a recent Strava run arrives.
- Training adjustments ready for review. Only a real, applicable pending change triggers an alert; the runner must review and accept it in the app.
- Long-run preparation on the preceding evening, at a chosen preparation time (18:00 by default).
- A race checklist on the preceding evening, linking to the runner's checklist and goal-time checkpoints.
- Strava reconnect alerts, once per reconnect episode, rather than temporary service failures.

Existing devices keep their earlier daily/weekly choices and congratulations. The four new categories start off for existing subscriptions. New opt-ins explain the update types and default quiet hours of 22:00–06:00; all choices are adjustable in Account. Requests from older clients that omit preferences preserve existing choices. There is no missed-run nudge.

Quiet hours use the profile time zone, including overnight periods and daylight-saving changes. Morning reminders wait for the allowed time on that local day. Other events use a durable per-device queue and are claimed before sending, preventing duplicates across restarts and overlapping instances. Events are checked again before delivery: cancelled/changed plans, accepted reviews, deleted/expired runs, disabled categories and fixed connections suppress stale alerts. Preparation is skipped if quiet hours would defer it beyond its preparation day. Run congratulations expire after two days. Failed sends are not repeated after claiming.

The queue stores event references and timings, not payloads, metrics or provider secrets. Its user-owned history and preferences appear in account export; deleting a device or account cascades to its delivery records. Old delivery history is pruned during sender passes; a reconnect episode's deduplication record remains while the connection still needs attention.

Weekly views and Monday previews include original phase-specific coaching context. The race checklist includes elapsed-time checkpoints based on the runner's own goal, labelled as even-pace references rather than course predictions or official cutoff advice. Direct Garmin sync and outbound weekly email remain separate integrations; see [the product review](slow-miles-review.md).

New notifications open the actual run instead of offering a quick Tick it action. Signed actions on older delivered notifications remain compatible. Manual logging provides immediate in-app feedback.

## Delivery requirements

- HTTPS and configured VAPID keys, as in [deploy.md](deploy.md). Deployment provisions a pair in App Service settings when both keys are missing, preserves existing pairs, and refuses to replace a partially configured pair. The default contact is `mailto:info@taperday.run`. Keys are never stored in the repository or printed in deployment logs. Without configured keys, Account → Notifications explains that notification delivery is not available yet.
- iPhone/iPad needs iOS/iPadOS 16.4+, Taperday installed on the Home Screen and opened from its icon, and notification permission granted from the runner's action. An ordinary iPhone browser tab cannot subscribe. Supported Android/desktop browsers also require permission.
- The app need not stay open. Focus modes, battery policies, offline devices, network and push services may delay delivery.
- **Azure SQL Basic does not keep App Service F1 running.** The existing worker sleeps until the next due time and never polls SQL, but its API process must be running. F1 may sleep or exhaust its own quota. A liveness ping is best effort, not an exact 06:00 guarantee. Reliable server scheduling needs supported always-on API hosting or a separately scheduled sender; this PR does not provision or purchase infrastructure.
- A reminder missed during sleep is sent later that same local day; a completely missed day is skipped. Devices are marked before sending, preferring a missed delivery to duplicates after a crash.

Tests use fake push/Strava services and disposable SQL only. Production VAPID settings and physical iPhone/Android delivery still require deployment/device verification. No test sends a real notification or calls real Strava.

After the signed-in profile loads, the app offers an Enable notifications button on supported devices that are not registered for that runner. Permission is requested only when the runner taps it, before token acquisition, to preserve the browser's user-activation requirement. Not now dismisses the offer; Account → Notifications remains available. An iPhone browser tab instead explains how to install the PWA. Blocked permissions and unavailable server configuration do not trigger permission requests.

## Read-only delivery report

The manually dispatched **Ops - Read notification delivery report** workflow is a read-only incident report: no email is needed, no pushes are sent and no settings, delivery claims, registrations or sync work are changed. It reads only aggregate counts from SQL and the last two days of push-provider HTTP statuses, Strava webhook statuses, worker severity and exception types from Application Insights. It does not select runner identities, activity measurements, endpoint/key values, event keys, tokens or free-form error text. Counts distinguish opted-out congratulations, quiet hours, recent imports, pending sync work and claimed/deferred/expired delivery windows. A claim means an attempt was reserved, not provider acceptance or phone display. Missing telemetry is an evidence gap. Production's environment policy permits only `main`; the workflow must be reviewed and available there before it can read live evidence.

## Two-hour delivery diagnostic

The manually dispatched **Two-hour PWA push test** production workflow accepts the consenting runner's exact sign-in email. It first reads only account/device metadata from production SQL, refuses ambiguous accounts or accounts with no opted-in devices, then configures absolute `PushTest__FirstAt` and `PushTest__TargetEmail` App Service settings. This is an operator action, not an automated test against production. No account email, device address, or key is committed to source.

The API attempts one generic test push after one hour, and a second one an hour later, to that runner's existing devices. It then stops; no recurring task is created. A nullable `LastTestPushAt` on each subscription and SQL rowversion claim each slot before sending, preventing duplicates across restarts/overlapping deployments. A crash or provider failure after claiming can miss a test. Expired subscriptions are removed. Daily reminder times and sent markers are unchanged.

Tests do not require an active training plan. Slots over 15 minutes late are skipped, so a sleeping server does not burst old diagnostics. Free App Service hosting and the device can still delay or prevent delivery. Push-service acceptance is not proof that a banner appeared on the phone. The worker records counts without email, endpoints, or keys. Missing `PushTest` settings disable this worker without querying SQL.

## Check or repair this device

Account → Notifications includes **Send test notification** and **Repair notification connection**. A test goes through the backend and the device's push service, needs no completed run or active plan, and opens Notifications when tapped. It sends immediately, including during quiet hours. Wait a minute between tests. “Accepted” means only that the push service accepted it: check the phone for actual display, and check Focus/OS notification settings if nothing appears.

If the browser loses or rotates its subscription, the next foreground visit or worker update detects the mismatch. Repair is a deliberate tap, never silent opt-in; it retains this device's settings and existing delivery claims where its server registration remains. An expired server registration can be deliberately re-enabled with the remembered choices. No reinstall is needed. Permission still needs to be allowed in system/browser settings, and iPhone still needs the installed Home Screen app. A device already lost before this version first identified it needs explicit opt-in; the app never guesses which of your other devices to replace.

Turning reminders off clears this account's recovery intent on this device. Another account cannot take over its endpoint or inherit its saved choices. **Daily workout reminders** and **Run congratulations** are independent; disabling one keeps the other and test delivery available. Ordinary reminder and congratulations sends retain their existing at-most-once policy. Production investigation and physical acceptance evidence are tracked in [issue #339's recovery report](qa/2026-12-02/notification-recovery.md).
