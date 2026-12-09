# Private coaching automation handover

The original pilot waited for a successful Garmin coaching review and exposed only MCP read/preview tools. That
prevented the owner's requested dynamic plan from operating without Garmin coaching access. This change supersedes
those two assumptions in [the original handover](private-coach-pilot-implementation.md), only for the configured
single-owner private pilot. Read [the current contract](../private-coach-pilot.md), [AGENTS.md](../../AGENTS.md) and
[how-we-ship.md](../how-we-ship.md) before continuing.

## Implemented behavior

- An independent worker reviews fresh owner-entered run feedback every 15 minutes. No Garmin settings, coaching API,
  model key or open assistant are required. Two unusually hard recent check-ins can trigger consented bounded easing;
  an optional Garmin ease review remains an additional signal. Missing evidence does not invent a change.
- Assistant read access, background easing and assistant writes are independent opt-ins. Existing accounts default
  assistant writes to false; revoking read access also revokes writes. The feature remains disabled by default and
  restricted to one configured owner with an active private prescription.
- MCP exposes `get_coaching_context`, `preview_plan_change`, `apply_plan_change` and `set_training_availability`.
  Applying requires separate write consent, an exact unexpired assistant preview and the shared automatic weekly
  budget. Stale evidence, edited feedback, consent changes and concurrent plan edits invalidate the proof.
- Availability uses the existing travel-break domain rules on future dates within the next 14 days, before the
  protected taper. It preserves the plan ID, benchmarks, logged work, gym and other days. No catch-up distance is
  added. The reason and assistant attribution appear in history and account export; the owner can restore the change.
- Easing remains at most 15% and at most one automatic revision per owner-local week. Calibration needs owner review.
  Goals, race pace, benchmark entry, consent and undo are not assistant tools. Larger progression changes remain
  reviewed. This is bounded adaptation of the existing plan, not arbitrary replacement or autonomous goal selection.
- Assistant context continues to withhold cached Strava data, Garmin-derived reviews and background revision details,
  provider credentials and raw health streams. Owner-entered evidence and first-party upload summaries remain allowed.

Existing JSON storage holds the extra consent/revision fields. Missing legacy consent fields deserialize to false;
there is no database model change. The client schema was regenerated from the actual API OpenAPI document.

## Validation and remaining live checks

The implementation PR records the final local check results and synthetic browser evidence. Focused tests cover
no-Garmin operation, retries/shutdown, permission separation/revocation, exact-preview idempotency, edited feedback,
weekly limits, travel/calendar/export/restore and owner/scope isolation. Do not infer production readiness from this
document alone.

Before enabling the live pilot:

1. Review the PR and validate a synthetic staging owner with durable Data Protection. Confirm the independent worker
   runs with the Garmin coach disabled, and a second account cannot read or mutate the pilot.
2. Complete a real external MCP client's Entra/PKCE onboarding with only `Coach.Mcp`. Protocol tests do not establish
   that Claude has completed OAuth or that the client invokes write tools without its own tool-level confirmation.
3. Verify read-only consent cannot write, explicit write consent permits bounded writes, and revocation takes effect.
   Check history, the approval link for calibration, and travel restore on a physical iPhone.
4. Confirm the private owner's live opt-ins and correct active plan through the normal owner setup. No real account
   was read or modified while developing this change. Do not reimport a JSON plan for routine reviews.

Keep real plans, IDs, trips, goals, health data and credentials outside this public repository. Use the normal
owner-directed staging-to-production release after acceptance; this handover does not authorize enabling other users.
