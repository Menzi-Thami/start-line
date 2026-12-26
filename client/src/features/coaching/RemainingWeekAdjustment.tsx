import { useId, useRef, useState } from 'react'
import { exactDistance, formatDate, formatDistance, type Units } from '../../lib/format'
import type { RemainingWeekProposal, SessionRevision, TrainingPlan } from '../../lib/types'
import { runTypeName } from './run-types'

export interface RemainingWeekActions {
  /** With `reported`, only the runner's own reports count (the coach's check after a rating). */
  reviewRemaining: (reported?: boolean) => Promise<RemainingWeekProposal>
  applyRemaining: (token: string, reported?: boolean) => Promise<void>
}
export function RemainingWeekAdjustment({
  current,
  units,
  actions,
}: {
  current: TrainingPlan
  units: Units
  actions: RemainingWeekActions
}) {
  const id = useId()
  const working = useRef(false)
  const [confirmed, setConfirmed] = useState(false)
  const [proposal, setProposal] = useState<RemainingWeekProposal | null>(null)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const run = async (work: () => Promise<void>) => {
    if (working.current) return
    working.current = true
    setBusy(true)
    setError(null)
    setMessage(null)
    try {
      await work()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Preview the week again.')
      setProposal(null)
    } finally {
      working.current = false
      setBusy(false)
    }
  }
  // A run that keeps its type (a long run stays a long run) says so; otherwise it becomes an easy run or a rest day.
  const describe = (c: SessionRevision) =>
    c.easyKm == null ? 'Rest day'
      : c.type ? `${c.type === c.originalType ? c.originalTitle : runTypeName(c.type)} · ${exactDistance(c.easyKm, units)}`
        : `Easy run · ${exactDistance(c.easyKm, units)}`
  return (
    <section className="section" aria-labelledby={id}>
      <h3 id={id}>Ease the rest of this week</h3>
      <p>Log what you ran first, then preview an easier rest of the week. Missed runs aren’t squeezed in elsewhere.</p>
      <label className="session-done">
        <input
          type="checkbox"
          checked={confirmed}
          disabled={busy}
          onChange={(e) => {
            setConfirmed(e.target.checked)
            setProposal(null)
          }}
        />
        I’ve logged the runs I did this week. Days without a run check-in can be treated as missed.
      </label>
      {!proposal ? (
        <button
          type="button"
          className="button button-quiet"
          disabled={!confirmed || busy}
          onClick={() => void run(async () => setProposal(await actions.reviewRemaining()))}
         aria-busy={busy}>
          {busy ? 'Reviewing…' : 'Preview the rest of this week'}
        </button>
      ) : (
        <div className="callout" aria-live="polite">
          <h4>{proposal.changes.length ? 'Your easier week — preview' : 'No further adjustment suggested'}</h4>
          <p>{proposal.summary}</p>
          <p>Your plan has not changed. Today and earlier days stay as recorded. Future weeks and the race stay as written.</p>
          <ul>
            {proposal.changes.map((c) => (
              <li key={c.date}>
                {formatDate(c.date)}: {c.originalTitle} · {exactDistance(c.originalKm, units)} → {describe(c)}
              </li>
            ))}
          </ul>
          <div className="submit-row">
            {proposal.changes.length > 0 && (
              <button
                type="button"
                className="button"
                disabled={busy}
                onClick={() =>
                  void run(async () => {
                    await actions.applyRemaining(proposal.token)
                    setProposal(null)
                    setConfirmed(false)
                    setMessage('Remaining week updated. Original workouts and actual runs are kept in the history.')
                  })
                }
               aria-busy={busy}>
                {busy ? 'Applying…' : 'Apply this easier week'}
              </button>
            )}
            <button type="button" className="button button-quiet" disabled={busy} onClick={() => setProposal(null)}>
              Keep my current plan
            </button>
          </div>
        </div>
      )}
      <p className="field-help">
        Runs stay easy and at most {formatDistance(8, units)}. For illness, injury or a longer break, rebuild from today instead.
      </p>
      {!!current.adjustments?.length && (
        <details>
          <summary>Original workouts and accepted adjustments</summary>
          <ul>
            {current.adjustments.map((c) => (
              <li key={c.date}>
                {formatDate(c.date)}: originally {c.originalTitle} · {formatDistance(c.originalKm, units)} → {describe(c)} (accepted{' '}
                {formatDate(c.appliedOn)})
              </li>
            ))}
          </ul>
        </details>
      )}
      {message && <p role="status">{message}</p>}
      {error && (
        <p role="alert" className="field-error">
          {error}
        </p>
      )}
    </section>
  )
}
