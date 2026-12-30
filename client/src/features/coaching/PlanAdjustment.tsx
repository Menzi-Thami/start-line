import { useId, useRef, useState } from 'react'
import { formatDate, formatDistance, formatPaceRange, inUnits, type Units } from '../../lib/format'
import type { CoachingProposal, RecoveryReadiness, TrainingPlan } from '../../lib/types'
import { ZONES } from '../plan/copy'
import { CoachNote } from './CoachNote'
import type { RemainingWeekActions } from './RemainingWeekAdjustment'
import type { LifeHappensActions } from '../plan/LifeHappens'
import type { BreakActions } from '../plan/PlanBreak'
import { count } from '../../lib/plural'

export interface AdjustmentActions extends Partial<RemainingWeekActions> {
  /** Planned time off, for a saved plan. */
  breaks?: BreakActions
  review: (recovery?: RecoveryReadiness) => Promise<CoachingProposal>
  focus?: (token: string, recovery: RecoveryReadiness) => Promise<{ tip: string; assisted: boolean }>
  apply: (token: string, recovery?: RecoveryReadiness) => Promise<void>
  /** Says no to the reviewed change: the plan stays as it is and the answer is kept in the coaching history. */
  decline?: (token: string, recovery?: RecoveryReadiness) => Promise<void>
  /** Life Happens on the plan: preview, apply and restore changes for a missed run, short day, travel, illness or a moved long run. */
  life?: LifeHappensActions
}
const RECOVERY_WORDS: Record<RecoveryReadiness, string> = {
  NotReported: 'not given',
  Ready: 'fresh',
  Tired: 'tired',
  Unwell: 'unwell',
}

/** How long runs have been holding up, which a fast short run never shows. */
const ENDURANCE: Record<NonNullable<NonNullable<CoachingProposal['review']>['durability']>, string> = {
  Unknown: 'Long-run endurance: log two long runs with how they felt and I can judge it',
  Building: 'Long-run endurance: building',
  Durable: 'Long-run endurance: strong, you’re holding up to the end',
  Fading: 'Long-run endurance: fading late in recent long runs, so they stay easy',
}

/** A preview never saves a call; the runner applies the exact proposal they reviewed. */
export function PlanAdjustment({ current, units, actions, initial = null }: { initial?: CoachingProposal | null; current: TrainingPlan; units: Units; actions: AdjustmentActions }) {
  const [proposal, setProposal] = useState<CoachingProposal | null>(initial)
  const [busy, setBusy] = useState(false)
  const [success, setSuccess] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [recovery, setRecovery] = useState<RecoveryReadiness>('NotReported')
  const recoveryId = useId()
  const working = useRef(false)
  const run = async (work: () => Promise<void>) => {
    if (working.current) return
    working.current = true
    setBusy(true)
    setError(null)
    setSuccess(null)
    try {
      await work()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That did not work. Try again.')
      setProposal(null)
    } finally {
      working.current = false
      setBusy(false)
    }
  }
  return (
    <section className="plan-adjustment" aria-label="Review upcoming training">
      <h3>Should next week change?</h3>
      <p>Review how your week went. Nothing changes until you apply it.</p>
      <div className="field">
        <label className="field-label" htmlFor={recoveryId}>
          How recovered do you feel for the week ahead?
        </label>
        <select
          id={recoveryId}
          className="input"
          value={recovery}
          disabled={busy}
          onChange={(e) => {
            setRecovery(e.target.value as RecoveryReadiness)
            setProposal(null)
            setSuccess(null)
          }}
        >
          <option value="NotReported">Not sure / prefer not to say</option>
          <option value="Ready">Recovered and ready</option>
          <option value="Tired">Still tired</option>
          <option value="Unwell">Unwell or not ready to train</option>
        </select>
      </div>
      {!proposal ? (
        <button
          type="button"
          className="button button-quiet"
          disabled={busy}
          onClick={() => void run(async () => setProposal(await actions.review(recovery)))}
         aria-busy={busy}>
          {busy ? 'Reviewing…' : 'Review my week'}
        </button>
      ) : (
        <>
          <h3>{proposal.upgradeFrom != null ? 'Updated training plan' : proposal.hasChanges ? 'Suggested training adjustment' : 'Keep training as planned'}</h3>
          {proposal.upgradeFrom != null && (
            <p>Your recovery and last week’s runs qualify you for an updated schedule. Your race goal and past workouts stay the same.</p>
          )}
          {proposal.review && (
            <div className="callout">
              <h4>
                Week of {formatDate(proposal.review.reviewedWeek)} → training from {formatDate(proposal.review.targetWeek)}
              </h4>
              <ul>
                <li>
                  {proposal.review.runsCompleted} of {proposal.review.runsPlanned} planned runs logged
                  {proposal.review.skipped > 0 && <> · {proposal.review.skipped} skipped</>}
                  {proposal.review.missingCheckIns > 0 && <> · {proposal.review.missingCheckIns} without a log</>}
                  {proposal.review.substitutions > 0 && <> · {count(proposal.review.substitutions, 'substitution')}</>}
                </li>
                <li>
                  {formatDistance(proposal.review.plannedKm, units)} planned
                  {proposal.review.reportedKm > 0 && <> · {formatDistance(proposal.review.reportedKm, units)} reported{proposal.review.unknownDistances > 0 && ' so far'}</>}
                </li>
                {proposal.review.unknownDistances > 0 && (
                  <li>
                    {proposal.review.reportedKm > 0
                      ? `The reported distance excludes ${count(proposal.review.unknownDistances, 'run')} logged without a distance.`
                      : 'Your check-ins count even without distances. Your actual weekly distance is unknown.'}
                  </li>
                )}
                {proposal.review.durability && <li>{ENDURANCE[proposal.review.durability]}</li>}
                {proposal.review.recoveryFromCheckIn && (
                  <li>
                    Using your daily check-in: {RECOVERY_WORDS[proposal.review.recovery]}. Choose an answer above to use that instead.
                  </li>
                )}
              </ul>
              {proposal.review.missingCheckIns > 0 && (
                <p>
                  Log completed runs and mark missed workouts as skipped before finalising. Strava syncing alone does not complete a
                  prescribed workout.
                </p>
              )}
              <p className="field-help">
                Weekly coaching only adds difficulty after three strong, fully logged weeks, and never in an easier or taper week.
              </p>
            </div>
          )}
          <p>
            {proposal.unsupportedReason ?? (proposal.hasChanges || proposal.upgradeFrom != null
              ? 'This is a preview. Your plan has not changed.'
              : 'Your plan stays as it is. To rebuild future weeks, use Change my plan.')}
          </p>
          {proposal.canApply && proposal.proposed.coaching?.at(-1) && <CoachNote note={proposal.proposed.coaching.at(-1)!} preview />}
          {proposal.canApply && !proposal.unsupportedReason && actions.focus && (
            <FocusTip key={proposal.token} ai={!!proposal.aiTips} ask={() => actions.focus!(proposal.token, recovery)} />
          )}
          {proposal.hasChanges && (
            <ul>
              {proposal.proposed.plan.weeks.flatMap((week) => {
                if (proposal.upgradeFrom != null && proposal.review && week.startDate < proposal.review.targetWeek) return []
                const before = current.weeks.find((item) => item.startDate === week.startDate)
                return before && JSON.stringify(before.sessions) !== JSON.stringify(week.sessions)
                  ? [
                      <li key={week.number}>
                        {proposal.upgradeFrom != null ? (
                          <details>
                            <summary>Week {week.number} · {formatDistance(before.plannedKm, units)} → {formatDistance(week.plannedKm, units)}</summary>
                            <ul>
                              {week.sessions.map((s) => (
                                <li key={s.date + s.type}>
                                  {formatDate(s.date)} · {s.title}{s.distanceKm > 0 && ` · ${formatDistance(s.distanceKm, units)}`}
                                  {s.type === 'LongRunRacePace' && <p className="field-help">{inUnits(s.detail, units)}</p>}
                                </li>
                              ))}
                            </ul>
                          </details>
                        ) : (
                          <>
                            Week {week.number}: {formatDistance(before.plannedKm, units)} → {formatDistance(week.plannedKm, units)} ·{' '}
                            {week.sessions.filter((s) => s.type !== 'Strength').map((s) => s.title).join(', ')}
                          </>
                        )}
                      </li>,
                    ]
                  : []
              })}
            </ul>
          )}
          {proposal.proposed.plan.paces.some((pace) => {
            const before = current.paces.find((p) => p.zone === pace.zone)
            return (
              before && (before.fastestSecondsPerKm !== pace.fastestSecondsPerKm || before.slowestSecondsPerKm !== pace.slowestSecondsPerKm)
            )
          }) && (
            <div>
              <h4>Pace changes</h4>
              <ul>
                {proposal.proposed.plan.paces.flatMap((pace) => {
                  const before = current.paces.find((p) => p.zone === pace.zone)
                  return before &&
                    (before.fastestSecondsPerKm !== pace.fastestSecondsPerKm || before.slowestSecondsPerKm !== pace.slowestSecondsPerKm)
                    ? [
                        <li key={pace.zone}>
                          {ZONES[pace.zone].name} pace: {formatPaceRange(before.fastestSecondsPerKm, before.slowestSecondsPerKm, units)} →{' '}
                          {formatPaceRange(pace.fastestSecondsPerKm, pace.slowestSecondsPerKm, units)}
                        </li>,
                      ]
                    : []
                })}
              </ul>
            </div>
          )}
          <div className="submit-row">
            {proposal.canApply && (
              <button
                type="button"
                className="button"
                disabled={busy}
                onClick={() =>
                  void run(async () => {
                    await actions.apply(proposal.token, recovery)
                    setSuccess(
                      proposal.hasChanges || proposal.upgradeFrom != null
                        ? 'Training updated. Your past workouts and completed runs stay unchanged.'
                        : 'Weekly review saved. Training stays as planned.',
                    )
                    setProposal(null)
                  })
                }
               aria-busy={busy}>
                {busy ? 'Applying…' : proposal.upgradeFrom != null ? 'Apply plan update' : proposal.hasChanges ? 'Apply this adjustment' : 'Keep this week as planned'}
              </button>
            )}
            {proposal.canApply && (proposal.hasChanges || proposal.upgradeFrom != null) && actions.decline && (
              <button
                type="button"
                className="button button-quiet"
                disabled={busy}
                onClick={() =>
                  void run(async () => {
                    await actions.decline!(proposal.token, recovery)
                    setSuccess('Suggestion declined. Your plan stays as it is, and your answer is in your coaching history.')
                    setProposal(null)
                  })
                }
              >
                {proposal.upgradeFrom != null ? 'Keep my current plan' : 'Decline this change'}
              </button>
            )}
            <button type="button" className="button button-quiet" disabled={busy} onClick={() => setProposal(null)}>
              Close preview
            </button>
          </div>
        </>
      )}
      {success && <p role="status">{success}</p>}
      {error && (
        <p className="field-error" role="alert">
          {error}
        </p>
      )}
    </section>
  )
}

function FocusTip({ ai, ask }: { ai: boolean; ask: () => Promise<{ tip: string; assisted: boolean }> }) {
  const [answer, setAnswer] = useState<{ tip: string; assisted: boolean } | null>(null)
  const [busy, setBusy] = useState(false)
  if (answer) return <p role="status"><strong>{answer.assisted ? 'AI pick' : 'Coach tip'}</strong> · {answer.tip}</p>
  return (
    <details>
      <summary>What should I focus on?</summary>
      {ai && <p className="field-help">Gemini can choose a tip using broad workload and attendance categories and a shortlist of tips. No names, routes or run files. You can skip this.</p>}
      <button type="button" className="button button-quiet" disabled={busy} onClick={async () => {
        setBusy(true)
        try {
          setAnswer(await ask())
        } catch {
          setAnswer({ tip: 'No extra tip available. You can still review your week.', assisted: false })
        } finally {
          setBusy(false)
        }
      }}>{busy ? 'Choosing…' : ai ? 'Get an AI tip' : 'Get a tip'}</button>
    </details>
  )
}
