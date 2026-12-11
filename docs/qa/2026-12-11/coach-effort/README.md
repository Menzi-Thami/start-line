# Effort-aware coach suggestions

The private weekly coach now distinguishes pace achieved from the effort it required. An owned completed run rated at
least two points above its prescribed RPE holds faster recommendations without needing a failed pace or heart-rate
comparison. Normal planned effort remains eligible for progress; missing ratings remain unknown.

One high-effort day does not create an easing reason by itself. Two distinct days contribute a reason to the existing
recovery/repeated-week decision. Faster time-trial calibration cannot override high effort or pain. Reviews and all
plan changes remain separate: only the owner's acceptance or explicit Apply writes the private prescription.

| Sequence / boundary | Evidence |
| --- | --- |
| On pace, above planned effort | Domain tests retain the pace win, show the high-effort flag and hold extra progression, even after a good week. |
| Missing watch pace / missing rating / expected hard effort | High effort remains visible without pace evidence; unknown ratings are not failure and planned hard work can still support a suggestion. |
| Repeated high effort and recovery | Existing easing thresholds remain; a suggestion is pending, never automatically applied. |
| Faster time trial versus high effort | The timed result remains visible but cannot create a faster-pace offer. |
| Rating or pain changed after a suggestion | API read projects NeedsReview; a stale Accept returns 409 without changing the plan or consuming its pending suggestion. Keep remains available. |
| Corrected rating, reload and acceptance | Eligibility is recomputed; only explicit acceptance changes the prescription, and repeated acceptance is refused. Saved reviews are not rewritten by reads. |
| Legacy automatic consent | Reads report it disabled, enabling requests return 400 without side effects, and real scheduled reviews leave the plan unchanged even with an old consent row. |
| Assistant versus owner | Existing read/preview, owner approval, receipt retry, revocation, expiry and account-isolation sequences still pass. The unused automatic writer and its registration were removed. |
| Responsive and accessible | The real card displays pace and effort together at 320/390/820/1440 widths, both themes, with scoped axe audits. Older faster advice has Keep but no Accept. |

Focused checks passed 56 domain cases, 71 API/SQL cases, 20 client component cases and 14 browser journeys. The PR records
complete required-suite and CI results for the final commit. These focused results do not establish live provider or
physical-device acceptance. All recordings, identities, plans and screenshots here are synthetic; SQL is disposable local
SQL only. Historical revisions and consent columns remain readable and no migration is required.

![Synthetic high effort, light phone](high-effort-light-390.png)

![Synthetic high effort, dark phone](high-effort-dark-390.png)
