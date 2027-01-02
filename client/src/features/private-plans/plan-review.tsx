import type { Ref } from 'react'
import type { DayOfWeek, TrainingPlan } from '../../lib/types'
import { DayChoice, DayPills } from '../builder/controls'
import { formatDate, formatDistance } from '../../lib/format'
import { WorkoutCard } from '../plan/WorkoutCard'

interface PickerProps { runDays: DayOfWeek[]; longRunDay: DayOfWeek | null; onChange: (runDays: DayOfWeek[], longRunDay: DayOfWeek | null) => void }

/** The runner's own running days, and which of them is the long run. */
export function PlanDayPicker({ runDays, longRunDay, onChange }: PickerProps) {
  return <>
    <DayPills legend="Which days can you run?" selected={runDays} onChange={days => onChange(days, longRunDay && days.includes(longRunDay) ? longRunDay : null)} />
    <DayChoice legend="Which one is your long run?" days={runDays} value={longRunDay} onChange={day => onChange(runDays, day)} />
    <p className="field-help">Some weeks keep their own days: race weeks, the week after a race, and a first week you start part-way through.</p>
  </>
}

/** The whole plan in full, as it would be saved. */
export function EverySession({ plan, summaryRef }: { plan: TrainingPlan; summaryRef?: Ref<HTMLElement> }) {
  return <details className="disclosure"><summary ref={summaryRef}>Review every session</summary>
    {plan.weeks.map(week => <div key={week.number}><h5>Week {week.number} · {formatDistance(week.plannedKm, 'km')}</h5><ul>{week.sessions.map(session => <li key={session.prescriptionId ?? `${session.date}|${session.type}`}><strong>{formatDate(session.date)} · {session.title}</strong>{session.distanceKm > 0 ? ` · ${formatDistance(session.distanceKm, 'km')}` : ''}{session.type === 'Strength' ? <p>{session.detail}</p> : <WorkoutCard session={session} units="km" showTitle={false} />}</li>)}</ul></div>)}
  </details>
}
