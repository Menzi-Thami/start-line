import './training-status.css'
import { formatDate, inUnits, type Units } from '../../lib/format'
import type { Session, TrainingPlan } from '../../lib/types'
import type { dayStatus } from './training-status'
import { WorkoutCard } from './WorkoutCard'
import { RunTypeTag } from '../shared/RunTypeTag'
import { isStrength, strengthSummary } from '../../lib/strength'

/**
 * The selected day's distance, pace and structure appear directly below its workout row at every width.
 */
export function DayPreview({ date, sessions, status, units, onOpen, id, paces }: {
  date: string; sessions: readonly Session[]; status: ReturnType<typeof dayStatus>; units: Units; onOpen: () => void; id: string
  paces?: TrainingPlan['paces']
}) {
  // The day reads as its run; strength on the same day sits in its own block underneath, never inside the run.
  const runs = sessions.filter(session => !isStrength(session))
  const strength = sessions.filter(isStrength)
  const headline = runs.length ? runs : sessions
  return <section id={id} className="day-preview panel" aria-label="Selected day preview" aria-live="polite">
    <p className="plan-kicker">{formatDate(date, 'long')}</p>
    <h3>{sessions.length ? headline.map(session => session.title).join(' + ') : status.kind === 'recovery' ? status.label : status.kind === 'outside' ? 'Nothing planned' : status.label.startsWith('Outside plan') ? 'Outside plan' : 'Rest day'}</h3>
    {runs.length > 0 && <p className="run-type-tags">{runs.map((session, i) => <RunTypeTag key={`${session.type}|${i}`} session={session} />)}</p>}
    <p className={`training-status is-${status.kind}`}><span aria-hidden="true">{status.icon}</span> {status.label}{sessions.length > 1 ? ` · ${sessions.length} sessions` : ''}</p>
    {/* A run day says it all in its workout card below; only days without a run need a line here. */}
    {runs.length === 0 && <p>{sessions.length ? inUnits(sessions[0]?.detail ?? '', units) : status.kind === 'recovery' ? status.detail : status.kind === 'outside' ? 'No training is scheduled for this day.' : 'Take time to recover. Any recorded activity stays separate from your prescription.'}</p>}
    {runs.length > 0 && <div className="day-preview-structure">
      {runs.map((session, i) => <div key={`${session.type}|${i}`} className="day-preview-session">
        <WorkoutCard session={session} units={units} pace={paces?.find(p => p.zone === session.zone)} showTitle={runs.length > 1} />
      </div>)}
    </div>}
    {strength.map(session => <div key={`${session.date}|${session.type}`} className="day-preview-strength" aria-label={`Strength: ${session.title}`}>
      <p className="plan-kicker">Strength{runs.length ? ' · after your run' : ''}</p>
      <p className="day-preview-session-title"><strong>{session.title}</strong></p>
      <p className="field-help">{strengthSummary(session)}</p>
    </div>)}
    <button type="button" className="button button-primary" onClick={onOpen}>Open day details <span aria-hidden="true">→</span></button>
  </section>
}
