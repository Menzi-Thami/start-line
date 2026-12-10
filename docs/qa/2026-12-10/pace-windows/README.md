# Pace windows verification

Frontend refinement based on staging `51893db`. The owner selected the Pace windows concept: show a frozen target
band, observed marker, larger work pace and plain language feedback, with quieter supporting parts.

The backend comparison, pace tolerances, saved activity/prescription, completion and coaching behavior are unchanged.
Only assessed, valid work windows get the graphic. Green On pace describes observations inside the planned range;
Near pace describes an API-accepted observation just outside it. Faster/slower observations are amber in both
directions. Partial/missing/unknown evidence and supporting parts never acquire a pace pass or gauge.

| Sequence / boundary | Verification |
| --- | --- |
| Three synthetic assessed work windows | On pace / Slower than planned / Faster than planned, with correct marker positions relative to the frozen band. |
| Accepted tolerance outside the nominal range | Near pace retains the original API status, a correctly positioned marker and an explanation. |
| Units and reload | Frozen guide and marker meaning remain identical in kilometres/miles and after reloading the recording. |
| Easy/strides/recovery | No strict stride or recovery grade. Supporting measurements remain visible with relaxed/walk-jog/easy guidance. |
| Missing/invalid/partial evidence and legacy payload | No invented marker, completion answer or green fallback; existing limitations stay visible. |
| Failed read / retry / account switch | Unavailable stays distinct from failure and no previous account's assessment remains. |
| Responsive and accessible | 320/390/820/1440 widths, light/dark, accessible gauge descriptions and scoped axe checks. |

Focused verification passed 16 component tests, typecheck, lint and 30 Chromium journeys. Copy validation found zero
issues across 4,748 pieces of copy. The PR records full-suite results and the final tested SHA separately; these focused
results do not establish the full suite or live staging/physical-device acceptance.

All screenshots and API fixtures are synthetic; no personal screenshot, plan, identifier or recording was committed.
The gauges are estimates of work windows, not proof of completed reps. No API/schema migration is required.

![Synthetic Pace windows, light phone](tempo-repeats-light-390.png)

![Synthetic Pace windows, dark phone](tempo-repeats-dark-390.png)

Other captures show the same real components at 320, 820 and 1440 pixels. Live-provider behavior, physical iPhone
behavior and release acceptance remain separate evidence, as required by the release workflow.
