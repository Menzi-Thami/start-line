import { useState } from 'react'
import { addDays, formatDate, type Units } from '../../lib/format'
import { count } from '../../lib/plural'
import type { TrainingPlan } from '../../lib/types'
import { breakToday, daysBetween, justBack } from '../plan/break-math'
import { PlanBreakForm, type BreakActions } from '../plan/PlanBreak'

/** Home while the runner is away, and for the first week back until they say how they feel. */
export function BreakCard({ plan, today, units, actions }: { plan: TrainingPlan; today: string; units: Units; actions: BreakActions }) {
  const away = breakToday(plan, today)
  const back = justBack(plan, today)
  const [change, setChange] = useState<'early' | 'longer' | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const rest = away ?? back
  if (!rest) return null

  const run = async (work: () => Promise<void>) => {
    setBusy(true)
    setError(null)
    try {
      await work()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That didn’t work. Try again.')
    } finally {
      setBusy(false)
    }
  }
  const left = away ? daysBetween(today, away.back) : 0
  // Days already back at training stay as they were, so more time after that is a new break from today, not a longer old one.
  const again = back && back.back < today
  return (
    <section className="panel home-card home-break" aria-label={away ? 'Your training break' : 'Back from your break'}>
      <p className="plan-kicker">{away ? 'On a break' : 'After your break'}</p>
      {away ? (
        <>
          <h2 className="home-card-heading">You’re on a training break</h2>
          <p>Your training resumes on {formatDate(away.back, 'long')}. {count(left, 'day')} remaining.</p>
        </>
      ) : (
        <>
          <h2 className="home-card-heading">Welcome back! How are you feeling?</h2>
          <p>We’ve adjusted your first week back.</p>
        </>
      )}
      {change === null ? (
        <div className="submit-row">
          {away
            // A break that starts today hasn't used up a day yet, so coming back early simply takes it away.
            ? <button type="button" className="button button-primary" disabled={busy} onClick={() => (away.from === today ? void run(() => actions.cancel(away.id)) : setChange('early'))}>Resume early</button>
            : <button type="button" className="button button-primary" disabled={busy} onClick={() => void run(() => actions.welcomeBack(rest.id))}>Ready to train</button>}
          <button type="button" className="button button-quiet" disabled={busy} onClick={() => setChange('longer')}>{away ? 'Extend break' : 'Need more time'}</button>
        </div>
      ) : (
        <PlanBreakForm key={change} plan={plan} today={today} units={units} actions={actions} datesOnly
          {...(again ? { from: today, reason: rest.reason } : { editing: rest })}
          back={change === 'early' ? today : addDays(rest.back > today ? rest.back : today, 3)}
          onDone={() => setChange(null)} />
      )}
      {error && <p className="field-error" role="alert">{error}</p>}
    </section>
  )
}
