# Weekly coach review: evidence and presentation

Baseline: `a7f6bc0` on staging/main. Branch: `feature/weekly-review-evidence`.
All data and images below are synthetic. They do not identify or inspect a real runner.

The card names the calendar week reviewed and labels its two different measures: whole-week Garmin distance and
matches to this plan's scheduled runs. A partial first week explains the shorter plan coverage. Unmatched or incomplete
recordings remain unverified. Historical labels lose relative prefixes such as “Today”, and heart-rate feedback
describes an estimated effort guide.

| Boundary | Verification |
| --- | --- |
| First plan week | Short and full-distance runs before the plan starts stay in the weekly total but cannot grade its first long run. |
| Nearby-day matching | An incompatible short/long recording or competing candidates cannot supply a missing session's heart rate. A unique eligible moved run still matches. |
| Missing summary distance | Heart-rate samples without usable distance produce incomplete-evidence notes, not a failed easy-run assessment. |
| Partial recorded run | A short same-day recording can be matched without reaching the completion threshold; its actual distance stays explicit. |
| Saved reviews | Read-time projection removes unsupported feedback; the original stored review and plan remain unchanged. |
| Plan lifecycle | Archive → read → replacement → read never carries an old plan's review into the new plan. |
| UI source and dates | React tests cover period labels, separate match counts, partial coverage, missing evidence and miles. |
| Browser layout | Actual card and production styles at 320/390/820/1440 widths, light/dark, emulated desktop/phone and Cape Town time zone. A later fake clock does not relabel the historical review. |

Focused checks passed: 42 domain cases, 34 integration cases (weekly coach and private pilot), 11 architecture cases,
7 component cases, 4 Chromium browser journeys, 9 copy-check cases, and model/migration agreement. Release build has
zero warnings/errors. See the PR for final-head full-suite/CI status.

The captures are after the fix, from the test-only `weekly-coach` fixture. The production build excludes that fixture.

![Synthetic partial-week review, light theme at phone width](light-390.png)

![Synthetic partial-week review, dark theme at phone width](dark-390.png)

These checks do not establish which live Garmin recording supplied an existing production review, whether a provider
summary arrived late, or physical iPhone behavior. No production review, recording, check-in or personal plan was
modified. The fix projects older saved reviews safely on read rather than rewriting their history.
