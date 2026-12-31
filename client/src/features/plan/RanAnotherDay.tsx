import { useEffect, useRef, useState } from 'react'
import { formatDate, formatDistance, formatDuration, type Units } from '../../lib/format'
import type { ActivitySummary } from '../../lib/types'

const dayOf = (date: string) => `${formatDate(date, 'weekday')} ${formatDate(date, 'dayMonth')}`

/** For a planned run nobody logged: pick the recording from another day that was it. */
export function RanAnotherDay({ runs, units, onChoose }: {
  runs: readonly ActivitySummary[]; units: Units; onChoose: (run: ActivitySummary) => Promise<void>
}) {
  const [open, setOpen] = useState(false)
  const trigger = useRef<HTMLButtonElement>(null)
  const label = useRef<HTMLParagraphElement>(null)
  // The button is replaced by the list and back, so focus follows.
  const show = useRef(false)
  useEffect(() => {
    if (show.current !== open) (open ? label : trigger).current?.focus({ preventScroll: true })
    show.current = open
  }, [open])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const choose = async (run: ActivitySummary) => {
    setBusy(true)
    setError(null)
    try {
      await onChoose(run)
    } catch (e) {
      setError(e instanceof Error ? e.message : 'That didn’t work. Try again.')
    } finally {
      setBusy(false)
    }
  }
  if (!open) return <button ref={trigger} type="button" className="link-button day-move" onClick={() => setOpen(true)}>I ran this on another day</button>
  return <div className="day-other-runs" role="group" aria-label="Which run was it?">
    <p ref={label} tabIndex={-1} className="field-label">Which run was it?</p>
    {runs.map(run => <button key={run.id} type="button" className="button button-quiet" disabled={busy} onClick={() => void choose(run)}>
      {dayOf(run.localDate)}, {run.distanceKm > 0 ? formatDistance(run.distanceKm, units) : formatDuration(run.movingSeconds)}
    </button>)}
    <button type="button" className="link-button" disabled={busy} onClick={() => setOpen(false)}>Cancel</button>
    {error && <p className="field-error" role="alert">{error}</p>}
  </div>
}
