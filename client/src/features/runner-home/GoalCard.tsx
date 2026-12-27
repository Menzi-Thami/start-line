import { useState } from 'react'
import { formatDuration, parseTimeSpan, type Units } from '../../lib/format'
import type { GoalReview } from '../../lib/types'
import { goalChanges } from './goal-prompt'

interface Props {
  review: GoalReview
  today: string
  units: Units
  onAccept: (token: string) => Promise<void>
  onKeep: (token: string) => Promise<void>
}

/** A suggested goal, faster or slower: the runner sees what it changes, then takes it or keeps their own. */
export function GoalCard({ review, today, units, onAccept, onKeep }: Props) {
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const { token, current, proposed } = review
  const from = parseTimeSpan(review.currentGoal)
  const to = review.suggestedGoal ? parseTimeSpan(review.suggestedGoal) : null
  if (!token || !current || !proposed || from === null || to === null) return null
  const faster = to < from
  const answer = async (send: (token: string) => Promise<void>) => {
    setBusy(true)
    setError(null)
    try {
      await send(token)
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That did not work. Try again.')
      setBusy(false)
    }
  }
  return (
    <section className="panel home-card" aria-label="Race goal review">
      <h2 className="home-card-heading">{faster ? 'You’re ready for a bigger challenge' : 'A steadier goal may suit you better'}</h2>
      <p><strong>{formatDuration(from)} → {formatDuration(to)}</strong></p>
      {open && <>
        {current.outlook && <p>{current.outlook.summary}</p>}
        <ul>{goalChanges(current, proposed, today, units).map(change => <li key={change}>{change}</li>)}</ul>
        <p className="field-help">Your completed runs, race date and running days stay as they are.</p>
      </>}
      <div className="submit-row">
        {open
          ? <button type="button" className="button button-primary" disabled={busy} aria-busy={busy} onClick={() => void answer(onAccept)}>{busy ? 'Updating…' : `Train for ${formatDuration(to)}`}</button>
          : <button type="button" className="button button-primary" onClick={() => setOpen(true)}>{faster ? 'Preview upgrade' : 'Preview change'}</button>}
        <button type="button" className="button button-quiet" disabled={busy} onClick={() => void answer(onKeep)}>Keep {formatDuration(from)}</button>
      </div>
      {error && <p className="field-error" role="alert">{error}</p>}
    </section>
  )
}
