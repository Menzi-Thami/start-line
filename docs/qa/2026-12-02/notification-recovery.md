# Notification recovery: issue #339

## Status

Implementation candidate, **production incident still unverified**. No production deployment, bulk subscription reset, VAPID rotation, unsolicited test push or real runner data mutation was performed in this investigation. Automated checks use synthetic identities, a fake push transport and disposable loopback SQL only.

The code establishes these defects, independently of the unverified incident cause:

- Account could identify this device only by its current endpoint hash. A lost/rotated subscription therefore looked like a fresh opt-out; preferences could not be recovered.
- There was no permanent, server-backed test or repair action. The worker had no subscription-change handler and the app did not recheck when returning to the foreground or updating the worker.
- The opt-in endpoint reassigned an existing subscription across accounts. It now rejects this rather than transferring it.
- Monitoring query 5 omitted HTTP 4xx push rejections from failure counts.

This workspace has no Azure identity, Azure CLI session or connected Application Insights tool. GitHub issue, workflow definitions and source were inspectable; live telemetry, production registration rows, VAPID pair continuity, Data Protection key continuity and the physical iPhone were not. These remain evidence gaps, not passed gates.

## Implemented behavior

Account → Notifications keeps Run congratulations, Daily workout reminders, Send test notification and Repair notification connection visible. Morning delivery can be disabled independently; older clients preserve that opt-out and existing devices keep their earlier settings.

An account-scoped local binding remembers only registration metadata and settings, never endpoints, encryption keys or tokens. The app matches existing subscriptions on first use of this version. On page load, foreground return, worker update or a supported subscription-change event it checks the current registration without requesting permission or registering anything. Missing/expired/wrong-key subscriptions need an explicit tap. Browsers that do not emit `pushsubscriptionchange` recover on the next foreground visit. Legacy devices whose subscription was already lost before this version established a binding require explicit opt-in with chosen settings; the app never guesses which of the runner's other devices it is.

Repair requests permission directly from the tap before token/network work, waits for an active worker, replaces a known owned subscription when necessary, and repairs an owned server device in place. Its settings, queued events, reminder dates and diagnostic claims survive. A provider-deleted registration can be deliberately re-enabled from the remembered choices. Nothing automatically restores an opt-out. Turning off deletes the server registration, clears local recovery intent, and unsubscribes only the matching browser endpoint. Different accounts cannot inherit the binding or take over an existing endpoint.

`POST /api/v1/me/reminders/devices/{id}/test` requires consented authentication, ownership and the current browser endpoint hash. It has a durable one-minute device cooldown claimed before sending with SQL rowversion, plus a three-request/minute caller limiter. The test does not need a plan or run, deliberately bypasses quiet hours, and does not affect scheduled-test or daily claims. It opens Account → Notifications. Results distinguish provider acceptance, expiry (404/410 cleanup), unavailable/uncertain delivery, and unreadable encrypted registration. Acceptance never claims a banner appeared. Writes are never automatically replayed after an uncertain response.

Retries of ordinary notifications remain at-most-once. This change deliberately preserves per-device deduplication instead of retrying an ambiguous send. The production incident provides no evidence yet that broader retry-policy changes are warranted.

Migration: `DeviceNotificationRecovery` adds nullable `LastManualTestPushAt` and `MorningReminders` (true for existing rows). It preserves existing VAPID keys, encrypted addresses and all saved preferences.

## Required production evidence and physical acceptance

1. On the existing authorized Azure identity, run [monitoring query 5 and the push status breakdown](../../monitoring.md#push-delivery-investigation-339) across the reported last-good period, the 26 November release and recent morning windows. Record only aggregate provider/status counts, worker exception categories and UTC windows. Separately verify that notifications are generated, claimed, deferred or expired and that the API worker is awake. F1 liveness pings are best effort.
2. Check production opted-in registration counts and the authorized device's permission, active worker and browser/server registration match. Privately verify account-to-runner continuity after sign-in changes. Do not publish identifiers or private query results.
3. Privately verify configured VAPID public/private pair and subject continuity, and Data Protection key persistence/unwrapping. Never rotate keys or reset subscriptions as a diagnostic. A successful deployment/configuration step is insufficient.
4. Use staging with isolated provider configuration or a controlled owner-authorized candidate and a consenting test identity. Staging normally has no push credentials. Validate a real installed iPhone Home Screen PWA in foreground, background and locked-screen states: deliberately send a test, observe actual display, and tap back to Notifications. Record OS/browser version, tested SHA, state, UTC time, provider result, observed display and tap outcome. Repeat after repair, worker update and sign-out/sign-in. Verify that blocking permission and explicitly turning off never silently re-enable.
5. Independently observe a scheduled morning reminder and a recent synthetic/test Strava congratulations notification; tap the latter and verify the exact actual-run destination. Duplicate webhook deliveries must not duplicate a congratulations message. Observe Android/desktop regressions too. Mocked/emulated engines do not satisfy physical acceptance.
6. Record the verified root cause and the evidence that this candidate addresses it, or implement the additional confirmed repair before release. Keep #339 open while evidence is missing. Follow PR → staging checks → owner's explicit production release in [how we ship](../../how-we-ship.md).

## Regression coverage

| Boundary | Automated evidence | Remaining limit |
| --- | --- | --- |
| Browser registration and intent | Component tests: lost/rotated subscription, retained disabled categories/times, server expiry, permission flow, opt-out and account switch | Physical iOS permission/subscription lifecycle |
| Worker and destinations | Worker tests: subscription-change notice, no credential fetch; exact run and test links; existing legacy tick actions | Actual OS display and tap handling |
| Persistence and ownership | SQL integration: repair retains device ID/preferences/claims/queue, stale/foreign/opted-out device rejection, anonymous test rejection, concurrent claims, durable cooldown, old-client preference preservation | Production registration and auth mapping |
| Provider transport | Real encryption with fake HTTP transport: 201, 401, 403, 404, 410, 429, 503, network uncertainty; one attempt; secret-free errors/logs | Live Apple acceptance and VAPID continuity |
| Scheduling | Existing daily, quiet-hour, DST, queue deduplication and run-congratulations suites, plus independent morning opt-out | Live hosting wake/scheduling and physical delivery |
| Settings UI | Browser journeys: failed repair/retry, missing/rotated/expired recovery, preserved preferences, test status, light/dark and phone–desktop widths | Emulation is not physical-device acceptance |

Validation results are recorded in the pull request for the tested candidate. No green automated count closes the production/device evidence gaps above.
