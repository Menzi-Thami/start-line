import { useEffect, useRef, useState } from 'react'
import { formatDate, formatDuration, formatPaceRange, type Units } from '../../lib/format'
import type { TrainingPlan } from '../../lib/types'
import { RunnerLoading } from '../shared/RunnerLoading'

import { bands, type Update } from './training-changes'

export function UpcomingPaces({ plan, today, units }: { plan: TrainingPlan; today: string; units: Units }) {
  const upcoming = plan.weeks.flatMap(w => w.sessions).flatMap(run => {
    if (run.date <= today || run.type === 'Strength') return []
    const ranges = bands(run.steps).filter(b => b.zone === 'Race').map(b => formatPaceRange(b.fastestSecondsPerKm, b.slowestSecondsPerKm, units))
    return ranges.length ? [{ run, pace: [...new Set(ranges)].join(', ') }] : []
  }).sort((a, b) => a.run.date.localeCompare(b.run.date))
  return <details className="upcoming-paces">
    <summary>Upcoming marathon paces</summary>
    {upcoming.length ? <ul>{upcoming.map(({ run, pace }) => <li key={run.prescriptionId ?? run.date + run.type}>
      {formatDate(run.date)} · {run.title}<br /><strong>{pace}</strong>
    </li>)}</ul> : <p>No upcoming marathon-pace blocks are scheduled.</p>}
  </details>
}

export function TrainingChange({ update, dismiss }: { update: Update; dismiss: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null)
  const [hold, setHold] = useState(false)
  const { report } = update
  useEffect(() => {
    const node = dialog.current
    if (node?.showModal) node.showModal()
    else node?.setAttribute('open', '')
    return () => node?.close?.()
  }, [])
  useEffect(() => {
    if (!report || hold) return
    const timer = window.setTimeout(dismiss, 10000)
    return () => window.clearTimeout(timer)
  }, [report, hold, dismiss])
  return <dialog ref={dialog} className="training-change" aria-label="Training update" onCancel={dismiss}
    onPointerDown={() => setHold(true)} onKeyDown={() => setHold(true)} onWheel={() => setHold(true)}>
    {!report ? <>
      <RunnerLoading immediate compact label="Updating your training…" detail={formatDuration(update.previous) + ' → ' + formatDuration(update.target)} />
      <button type="button" className="link-button" onClick={dismiss}>Hide while saving</button>
    </> : <>
      <h2>Training updated</h2>
      <p>Target · {formatDuration(update.previous)} → <strong>{formatDuration(update.target)}</strong></p>
      {report.from && report.to && <p>Marathon pace · {report.from === report.to ? 'unchanged at ' : report.from + ' → '}<strong>{report.to}</strong></p>}
      <p role="status">{report.changed.length ? report.changed.length + (report.changed.length === 1 ? ' workout' : ' workouts') + ' with new pace targets' : 'No individual workout pace changes found.'}</p>
      {report.changed.length > 0 && <ul tabIndex={0} aria-label="Updated workouts">{report.changed.map(run => <li key={run.id}>
        <strong>{formatDate(run.date)} · {run.title}</strong><br />{run.from} → {run.to}
      </li>)}</ul>}
      <p>Distances, gym sessions and completed runs stay the same.</p>
      <button type="button" className="button" onClick={dismiss}>Done</button>
      {!hold && <div className="training-change-timer" aria-hidden="true" />}
    </>}
  </dialog>
}
