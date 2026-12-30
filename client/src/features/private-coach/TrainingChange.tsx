import { useEffect, useRef, useState } from 'react'
import { formatDate, formatDuration, formatPaceRange, type Units } from '../../lib/format'
import type { TrainingPlan } from '../../lib/types'
import { RunnerLoading } from '../shared/RunnerLoading'

type Workout = TrainingPlan['weeks'][number]['sessions'][number]
type Band = { fastestSecondsPerKm: number; slowestSecondsPerKm: number }

function bands(steps: Workout['steps']): Band[] {
  const result: Band[] = []
  for (const step of steps) {
    const { fastestSecondsPerKm, slowestSecondsPerKm } = step
    if (step.zone === 'Race' && fastestSecondsPerKm != null && slowestSecondsPerKm != null)
      result.push({ fastestSecondsPerKm, slowestSecondsPerKm })
    if (step.steps?.length) result.push(...bands(step.steps))
  }
  return result
}

export function trainingChanges(before: TrainingPlan, after: TrainingPlan, units: Units) {
  const all = (plan: TrainingPlan) => plan.weeks.flatMap(w => w.sessions)
  const key = (run: Workout) => run.prescriptionId ?? run.date + run.type
  const old = new Map(all(before).map(run => [key(run), run]))
  const label = (list: Band[]) => [...new Set(list.map(b => formatPaceRange(b.fastestSecondsPerKm, b.slowestSecondsPerKm, units)))].join(', ')
  const changed = all(after).flatMap(run => {
    const previous = old.get(key(run))
    if (!previous || run.type === 'Strength') return []
    const from = bands(previous.steps)
    const to = bands(run.steps)
    if (!to.length || !from.length || JSON.stringify(from) === JSON.stringify(to)) return []
    return [{ id: key(run), date: run.date, title: run.title, from: label(from), to: label(to) }]
  }).sort((a, b) => a.date.localeCompare(b.date))
  const race = (plan: TrainingPlan) => label(plan.paces.filter(p => p.zone === 'Race'))
  return { changed, from: race(before), to: race(after) }
}

export type Update = { previous: number; target: number; report?: ReturnType<typeof trainingChanges> }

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
