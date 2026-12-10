# Private coaching automation verification

> Historical evidence for initial commit `30816ac`. The owner subsequently expanded the pilot to Progress / Hold / Ease.
> Use [the bidirectional evidence](../private-coach-bidirectional/README.md) and the PR's latest exact-head validation for that change.

Branch: `feature/private-coach-automation`, based on production `95288d1`. Synthetic data only; disposable loopback
SQL Server, injected clocks and local browser fixtures. No live account, Garmin configuration or real training plan
was read or changed. The implementation PR records the final tested SHA, complete suite outcome and CI status.

The pilot can review owner-authored feedback without Garmin coaching access. MCP writes require a separate opt-in;
reading/suggesting and background easing remain independent permissions. There are no new Home controls. Plan keeps
the settings and change history, with the existing Restore action for travel adjustments.

| Sequence or boundary | Verification |
| --- | --- |
| No Garmin access | Automatic easing works with the Garmin coach disabled and no watch review, after two distinct hard-feedback days and owner consent. Optional watch disagreement does not discard owner feedback. |
| Worker lifecycle | Disabled means no service resolution. A request or DI-resolution timeout retries on the next pass. Shutdown reaches the running review. Each pass opens a fresh scope. |
| Separate permissions | Read access starts without writes. Write permission is disabled until read access is on. Save failure rolls back visibly; retry/reload persists; revoking read access clears writes and preserves independent automatic easing. Legacy consent defaults writes to false. |
| Exact proposal | Assistant easing uses the protected preview token. Successful retries return the same revision. Revoked consent or feedback edited on the same already-protected day invalidates the proposal. |
| Shared weekly limit | Assistant easing and background easing share one automatic revision per owner-local week. Written-plan floors prevent repeated reductions from compounding. |
| Travel in place | Only eligible future running in the stated interval is removed. The same plan, logged sessions, gym, benchmarks and outside dates remain. Repeating the request adds no change or catch-up mileage. |
| Calendar/export/restore | The paused run disappears from the private calendar; the reason and assistant attribution survive account export. Owner Restore recovers the original workout and keeps benchmarks. |
| Invalid travel | Today, past, reversed and out-of-horizon dates are refused without changing the plan. Existing domain protections retain logged work, adjustments, race and taper. |
| MCP isolation | Four named tools, with only context/preview marked read-only. `approved=true` cannot replace stored consent. Scope, issuer, owner, revocation and provider-data exclusion tests remain in place. |
| Calibration and goals | Calibration always needs owner review. No assistant tool writes a benchmark, changes consent/goal/race pace, replaces the plan or undoes a revision. |
| UI and account changes | Ten focused Chromium journeys cover light/dark, desktop/emulated phone, lost-response retry, refresh failure and account-switch isolation. Permission captures check 320/390/1440 widths without horizontal overflow. |

Focused UI verification passed 40 tests; the focused browser suite passed 10 journeys. Backend verification passed
2,300 tests (1,464 domain, 242 application, 11 architecture and 583 SQL/API integration), with zero skipped tests.
The Release build has zero warnings/errors, and EF reports no model changes since the last migration. Existing JSON
storage carries the extra consent and revision fields; the API types were regenerated from actual OpenAPI output.
Copy verification found zero spelling/style problems across 4,718 pieces of copy; its nine checker tests passed.
The full client suite passed 1,242 tests in 159 files, along with lint, TypeScript, production build, security
regressions and a dependency audit with zero reported vulnerabilities. See the PR for the final broad browser result.

![Synthetic private automation permissions, light theme](light-390.png)

![Synthetic private automation permissions, dark theme](dark-390.png)

The other captures record the same controls at 320 and 1440 pixels. These images do not establish physical iPhone
behavior, live Entra/PKCE onboarding, an external Claude connection, the accuracy of a forecast or staging acceptance.
Follow [the automation handover](../../../handovers/private-coach-automation.md) for the remaining live checks.
