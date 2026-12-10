# Session-purpose scoring acceptance

The run-analysis assessment separates recorded completion, execution against this session's purpose, and confidence in the evidence. Synthetic browser fixtures exercise the actual ActivityPage and assessment components. They do not prove live Strava, physical watch or iPhone behavior.

## Risk and acceptance matrix

| Scenario | Required result | Coverage |
| --- | --- | --- |
| Easy run plus short strides | Main easy section determines its pace observation; short strides and walk/jog recoveries are not pace-graded; no equal-part percentage or definitive inferred-rep failure | Domain policy tests, component tests, browser journey |
| Easy run slower than guide | Recorded volume stays visible; slower pace does not become a failed easy session | Domain policy tests, browser journey |
| Long/steady/threshold/race-pace work | Session purpose and appropriate continuous observations are distinct from completion and subjective effort | Domain policy tests, component tests |
| Intervals/fartlek with inferred boundaries | Recording is estimated; individual work repetitions cannot be certified as completed or failed from unmarked windows. Sustained reps (3 min or more, at least 90% recorded) show their frozen guide, observed pace and an Estimated comparison; shorter reps show their pace and say they are too short to compare | Domain policy tests, component tests, browser journey |
| Tempo/race-pace work in repetitions | Each sustained rep is compared with its own frozen guide as an estimate; recoveries stay ungraded. The session summary needs every work rep compared: all within gives within, one direction gives faster or slower, mixed gives a runner check. Faster is descriptive, never a stronger pass; one fast rep never stands in for the rest. The combined pace is all work time over all work distance | Domain policy tests (nested, flattened and JSON reload), component tests, browser journey (themes, widths, miles) |
| Hills | Flat-road pace does not decide success; effort needs a runner check | Domain policy tests, browser journey |
| Progression | Inferred stage order does not establish a successfully executed progression | Domain policy tests, browser journey |
| Race | Recorded race volume and available goal context remain separate from easy-run pace guidance | Domain policy tests, browser journey |
| Missing or partial recording | Unknown/shorter completion and unassessed execution remain honest; no automatic green pass | Domain policy tests, browser journey |
| Existing recording with no new assessment | Legacy payload remains usable without resurrecting the old universal pace score | Component/browser compatibility coverage |
| Saved recording after reload | Upload, detail and list assess the frozen stage and prescription snapshots consistently; transient workout steps and later plan changes cannot alter the assessment | Domain snapshot tests, SQL import/reload/list regression |
| Reload and changed account | The same synthetic recording retains its assessment after reload; a different identity cannot display the previous owner's assessment | Browser fixture with synthetic authentication and scoped API responses |
| Rendering | Light/dark, phone/tablet/desktop widths, kilometre/mile formatting, no overflow | Browser journey and screenshots in test-results |

All automated data is constructed, with fake API responses or disposable local SQL as appropriate. The browser fixture includes a test-only account-switch control and deliberately holds the next owner's API response while checking that the previous assessment is removed. It does not establish live authentication behavior.

## Validation record

Focused results, the tested commit, the complete scripts/check.sh result, GitHub checks and the staging deployment outcome are recorded in the PR. Screenshots are emitted to Playwright test-results rather than overwriting historical QA images. Production is outside this staging change.

## Pace windows presentation refinement

The owner selected the Pace windows design for assessed work: visible frozen guide, observed marker, readable
On pace / Near pace / Faster than planned / Slower than planned feedback, and compact ungraded support rows.
This does not change comparison policy, tolerances or confidence. See [the new UI sequence matrix and captures](../2026-12-10/pace-windows/README.md)
for scoped evidence and the PR for the final implemented SHA and release results.
