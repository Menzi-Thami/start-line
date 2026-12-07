import './workout-card.css'
import type { ReactNode } from 'react'
import { inUnits, type Units } from '../../lib/format'
import type { PaceZoneRange, Session } from '../../lib/types'
import { RunWalkChip } from './RunWalkChip'
import { workoutView, type WorkoutRow } from './workout-model'

function Row({ row }: { row: WorkoutRow }) {
  if (row.kind === 'Repeat') {
    return <li className="workout-row workout-repeat">
      <p className="workout-row-head">
        <span className="workout-row-label">{row.label} <span className="workout-times" aria-hidden="true">× {row.times}</span><span className="visually-hidden">, {row.times} times</span></span>
      </p>
      <ol className="workout-subrows">{row.rows?.map((child, i) => <Row key={i} row={child} />)}</ol>
    </li>
  }
  return <li className={`workout-row workout-row-${row.kind.toLowerCase()}`}>
    <p className="workout-row-head">
      <span className="workout-row-label">{row.label}</span>
      {row.amount && <span className="workout-row-amount mono">{row.amount}</span>}
    </p>
    {(row.pace || row.note) && <p className="workout-row-detail">{[row.pace, row.note].filter(Boolean).join(' · ')}</p>}
  </li>
}

/**
 * A planned run, read at a glance: its total and work pace, a thin profile, each stage once (a repeat shows its block
 * once with its count), then one short cue. The plan's own words that the stages don't already say sit behind "Workout
 * notes", so nothing the coach wrote is lost and nothing is said twice. It never changes or completes the session.
 */
export function WorkoutCard({ session, units, pace, kicker, status, showTitle = true, showRunWalk = true, children }: {
  session: Session
  units: Units
  /** The session zone's pace for the week, used only when a session has no steps of its own (older saved plans). */
  pace?: PaceZoneRange
  kicker?: string
  status?: string
  showTitle?: boolean
  /** Off where the run/walk chip already sits beside the session's name. */
  showRunWalk?: boolean
  /** Actions for this workout (download, move), shown under it. */
  children?: ReactNode
}) {
  const view = workoutView(session, units, pace)
  const structured = view.rows.length > 0
  // A structured session's description repeats its stages, so it moves into the notes; a plain run's is its one cue.
  const detail = inUnits(session.detail, units)
  const cue = structured ? (session.targetRpe ? `Target effort ${session.targetRpe}/10` : null) : detail || null
  const notes = [structured ? detail : null, session.purpose ? `Why: ${inUnits(session.purpose, units)}` : null].filter((note): note is string => !!note)
  return <div className="workout-card" data-structured={structured || undefined}>
    {kicker && <p className="workout-kicker">{kicker}</p>}
    {showTitle && <p className="workout-title">{session.title}</p>}
    {status && <p className="workout-status day-summary-status">{status}</p>}
    {(view.total || view.workPace) && <dl className="workout-metrics">
      {view.total && <div><dt>{view.total.label}</dt><dd className="mono">{view.total.value}</dd></div>}
      {view.workPace && <div><dt>{view.workPace.label}</dt><dd className="mono">{view.workPace.value}</dd></div>}
    </dl>}
    {showRunWalk && <RunWalkChip runWalk={session.runWalk} />}
    {view.profile && <div className="workout-profile">
      <div className="workout-profile-bars" aria-hidden="true">
        {view.profile.bars.map((bar, i) => <span key={i} className={`workout-bar is-${bar.intensity}`} style={{ flexGrow: bar.share }} />)}
      </div>
      {!view.profile.toScale && <p className="workout-profile-note">Stages in order, not to scale</p>}
    </div>}
    {structured && <ol className="workout-rows" aria-label={`${session.title} stages`}>{view.rows.map((row, i) => <Row key={i} row={row} />)}</ol>}
    {cue && <p className="workout-cue">{cue}</p>}
    {notes.length > 0 && <details className="workout-notes">
      <summary>Workout notes</summary>
      {notes.map(note => <p key={note}>{note}</p>)}
    </details>}
    {children}
  </div>
}
