import { useId, useState } from 'react'
import { addDays, formatDate, formatDistance, formatDuration, parseTimeSpan, type Units } from '../../lib/format'
import { count } from '../../lib/plural'
import { WEEK, type BreakPreview, type BreakRequest, type DayOfWeek, type TrainingBreak, type TrainingPlan } from '../../lib/types'
import { ACTIVITIES, daysBetween, goalNote, isRecovery, REASONS, wayBack } from './break-math'
import { FEASIBILITY } from './goal-words'
import './plan-break.css'

export interface BreakActions {
  preview: (request: BreakRequest) => Promise<BreakPreview>
  save: (request: BreakRequest, token: string) => Promise<void>
  cancel: (id: string) => Promise<void>
  welcomeBack: (id: string) => Promise<void>
}

const MAX_DAYS = 182
const problem = (e: unknown) => (e instanceof Error ? e.message : 'That didn’t work. Try again.')

/** Before and after, side by side, so nothing about the change is a surprise. */
function Impact({ preview, reason, race, today, units }: { preview: BreakPreview; reason: BreakRequest['reason']; race: string; today: string; units: Units }) {
  const isOver = preview.back <= today
  const { before, after } = preview
  const goal = (value: string) => formatDuration(parseTimeSpan(value) ?? 0)
  const km = (value: number | null) => (value == null ? 'None' : formatDistance(value, units))
  const rows: [string, string, string][] = [
    ['Goal', goal(before.goal), goal(after.goal)],
    ...(before.feasibility === 'InsufficientEvidence' ? [] : [['Goal difficulty', FEASIBILITY[before.feasibility], FEASIBILITY[after.feasibility]] as [string, string, string]]),
    ...(before.raceDate === after.raceDate ? [] : [['Race day', formatDate(before.raceDate), formatDate(after.raceDate)] as [string, string, string]]),
    [isOver ? 'Next seven days' : 'Return week', km(before.returnWeekKm), km(after.returnWeekKm)],
    [isOver ? 'Next long run' : 'First long run back', km(before.firstLongRunKm), km(after.firstLongRunKm)],
  ]
  const note = goalNote(preview)
  const slower = preview.suggestedGoal ? parseTimeSpan(preview.suggestedGoal) : null
  return (
    <>
      <h3>{isOver ? 'Good to have you back' : REASONS.find((r) => r.value === reason)?.headline}</h3>
      <p>
        <strong>{formatDate(preview.from)} to {formatDate(addDays(preview.back, -1))}</strong> · {count(preview.days, 'day')}. {isOver ? 'You were back' : 'Training resumes'} on {formatDate(preview.back, 'long')},{' '}
        {preview.daysToRace === 0 ? `the day of ${race}` : `${count(preview.daysToRace, 'day')} before ${race}`}.
      </p>
      <table className="break-impact">
        <thead><tr><th scope="col"><span className="visually-hidden">What changes</span></th><th scope="col">Before</th><th scope="col">After</th></tr></thead>
        <tbody>{rows.map(([label, was, now]) => <tr key={label}><th scope="row">{label}</th><td>{was}</td><td>{now}</td></tr>)}</tbody>
      </table>
      <p>{wayBack(preview)} Nothing from your break counts as missed, and you never make up the distance.</p>
      {preview.from < today && <p>Runs you logged since {formatDate(preview.from)} stay. The rest come off your plan.</p>}
      {note && <p>{note}</p>}
      {slower !== null && <p>About {formatDuration(slower)} would suit the time that’s left. You can change your goal whenever you like.</p>}
      {isRecovery(reason) && <p className="field-help">You come back with easy running only. Don’t run through pain, fever or chest symptoms, and see a doctor or physio if it doesn’t settle.</p>}
      {preview.clearsChanges && <p className="field-help">Runs you moved or shortened from then on go back to how the plan wrote them.</p>}
    </>
  )
}

interface FormProps {
  plan: TrainingPlan
  today: string
  units: Units
  actions: BreakActions
  /** The break being changed. Without one, this plans a new break. */
  editing?: TrainingBreak
  /** Starting dates: the day the runner came from, or a new return date to look at. */
  from?: string
  back?: string
  reason?: BreakRequest['reason']
  /** Only the return date changes: coming back early, or staying away longer. */
  datesOnly?: boolean
  onDone?: (saved: boolean) => void
}

/** Planned time off: when, why and how much running. The runner sees what it does to the plan before anything is saved. */
export function PlanBreakForm({ plan, today, units, actions, editing, from: startFrom, back: startBack, reason: startReason, datesOnly = false, onDone }: FormProps) {
  const id = useId()
  const [from, setFrom] = useState(editing?.from ?? startFrom ?? today)
  const [back, setBack] = useState(startBack ?? editing?.back ?? '')
  const [reason, setReason] = useState<BreakRequest['reason']>(editing?.reason ?? startReason ?? 'Holiday')
  const [activity, setActivity] = useState<BreakRequest['activity']>(editing?.activity ?? 'Rest')
  const [days, setDays] = useState<DayOfWeek[]>(editing?.days ?? [])
  const [preview, setPreview] = useState<{ request: BreakRequest; result: BreakPreview } | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const started = !!editing && editing.from < today
  // A new break can have begun already, or be over: the plan catches up with what happened.
  const already = !editing && !!from && from < today
  const recovering = isRecovery(reason)
  // Nothing is left to plan once it's over.
  const chosen = recovering || (!editing && back && back <= today) ? 'Rest' : activity
  const length = from && back ? daysBetween(from, back) : 0
  const ready = length > 0 && (chosen !== 'Flexible' || days.length > 0)
  const latest = [plan.race.date, addDays(from || today, MAX_DAYS)].sort()[0]!
  const edit = () => { setPreview(null); setError(null) }

  const run = async (work: () => Promise<void>) => {
    setBusy(true)
    setError(null)
    try {
      await work()
    } catch (e) {
      setPreview(null)
      setError(problem(e))
    } finally {
      setBusy(false)
    }
  }

  const look = (moveRace = false) => {
    const request: BreakRequest = { from, back, reason, activity: chosen, days: chosen === 'Flexible' ? days : null, moveRace, id: editing?.id ?? null }
    void run(async () => setPreview({ request, result: await actions.preview(request) }))
  }
  const confirm = () => {
    if (!preview) return
    void run(async () => {
      await actions.save(preview.request, preview.result.token)
      onDone?.(true)
    })
  }

  if (preview) {
    const { request, result } = preview
    return (
      <div className="break-preview" aria-live="polite">
        <Impact preview={result} reason={request.reason} race={plan.race.name} today={today} units={units} />
        {result.canMoveRace && (
          <label className="session-done" htmlFor={`${id}-move`}>
            <input id={`${id}-move`} type="checkbox" checked={request.moveRace} disabled={busy} onChange={(e) => look(e.target.checked)} /> My race date can move. Shift everything after the break.
          </label>
        )}
        <div className="submit-row">
          <button type="button" className="button button-primary" disabled={busy} aria-busy={busy} onClick={confirm}>{busy ? 'One moment…' : 'Confirm break'}</button>
          <button type="button" className="button button-quiet" disabled={busy} onClick={edit}>Change dates</button>
        </div>
      </div>
    )
  }

  return (
    <div className="life-happens-form break-form">
      <div className="life-happens-dates">
        {!datesOnly && (
          <div className="field">
            <label className="field-label" htmlFor={`${id}-from`}>First day away</label>
            <input id={`${id}-from`} type="date" className="input" min={started ? from : editing || datesOnly ? today : plan.startDate} max={addDays(plan.race.date, -1)} value={from} disabled={started} onChange={(e) => { setFrom(e.target.value); edit() }} />
          </div>
        )}
        <div className="field">
          <label className="field-label" htmlFor={`${id}-back`}>Back to training on</label>
          <input id={`${id}-back`} type="date" className="input" min={started ? today : addDays(from || today, 1)} max={latest} value={back} onChange={(e) => { setBack(e.target.value); edit() }} />
        </div>
      </div>
      {length > 0 ? <p className="field-help">{count(length, 'day')} away.</p> : !editing && !datesOnly && <p className="field-help">Didn’t see it coming? Pick the day it began, even if you’re back already.</p>}
      {!datesOnly && (
        <div className="field">
          <label className="field-label" htmlFor={`${id}-reason`}>Reason</label>
          <select id={`${id}-reason`} className="input" value={reason} onChange={(e) => { setReason(e.target.value as BreakRequest['reason']); edit() }}>
            {REASONS.map((r) => <option key={r.value} value={r.value}>{r.label}</option>)}
          </select>
        </div>
      )}
      {!datesOnly && !(already && back && back <= today) && (recovering ? <p className="field-help">Rest completely for now. You can come back early if you recover sooner.</p> : (
        <fieldset className="break-choices">
          <legend className="field-label">{already ? 'For the days still to come' : 'While you’re away'}</legend>
          {ACTIVITIES.map((a) => (
            <label key={a.value}>
              <input type="radio" name={`${id}-activity`} checked={activity === a.value} onChange={() => { setActivity(a.value); edit() }} />
              <span><strong>{a.label}</strong> <span className="field-help">{a.note}</span></span>
            </label>
          ))}
        </fieldset>
      ))}
      {!datesOnly && chosen === 'Flexible' && (
        <fieldset className="break-days">
          <legend className="field-label">Days you can run</legend>
          {WEEK.map((day) => (
            <label key={day}>
              <input type="checkbox" checked={days.includes(day)} onChange={() => { setDays((all) => (all.includes(day) ? all.filter((d) => d !== day) : [...all, day])); edit() }} /> {day}
            </label>
          ))}
        </fieldset>
      )}
      <div className="submit-row">
        <button type="button" className="button button-quiet" disabled={busy || !ready} aria-busy={busy} onClick={() => look()}>{busy ? 'Working it out…' : 'Show what changes'}</button>
        {onDone && (editing || datesOnly) && <button type="button" className="button button-quiet" disabled={busy} onClick={() => onDone(false)}>Not now</button>}
      </div>
      {error && <p className="field-error" role="alert">{error}</p>}
    </div>
  )
}

/** Breaks still to come or under way, each with a way to change it. */
export function PlannedBreaks({ plan, today, units, actions }: { plan: TrainingPlan; today: string; units: Units; actions: BreakActions }) {
  const [editing, setEditing] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  // One entered afterwards stays here for a week, in case the dates were wrong.
  const ahead = (plan.breaks ?? []).filter((b) => b.back > today || (b.enteredOn && today < addDays(b.enteredOn, 7)))
  if (ahead.length === 0) return null
  const cancel = async (rest: TrainingBreak) => {
    setBusy(true)
    setError(null)
    try {
      await actions.cancel(rest.id)
    } catch (e) {
      setError(problem(e))
    } finally {
      setBusy(false)
    }
  }
  return (
    <div className="life-happens-changed">
      <h3>Your breaks</h3>
      <ul>
        {ahead.map((b) => {
          const dates = `${formatDate(b.from)} to ${formatDate(addDays(b.back, -1))}`
          return (
            <li key={b.id}>
              <span>{REASONS.find((r) => r.value === b.reason)?.label} · {dates}</span>
              <span className="break-actions">
                {b.back > today && <button type="button" className="link-button" disabled={busy} aria-expanded={editing === b.id} aria-label={`Change the break from ${dates}`} onClick={() => setEditing(editing === b.id ? null : b.id)}>Change</button>}
                {(b.from >= today || b.enteredOn) && <button type="button" className="link-button" disabled={busy} aria-label={`Cancel the break from ${dates}`} onClick={() => void cancel(b)}>Cancel break</button>}
              </span>
              {editing === b.id && <PlanBreakForm key={b.back} plan={plan} today={today} units={units} actions={actions} editing={b} onDone={() => setEditing(null)} />}
            </li>
          )
        })}
      </ul>
      {error && <p className="field-error" role="alert">{error}</p>}
    </div>
  )
}
