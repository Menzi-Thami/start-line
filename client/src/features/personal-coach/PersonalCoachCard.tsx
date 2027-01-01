import { useState } from 'react'
import { addDays, formatDate, formatDistance, formatPaceRange, type Units } from '../../lib/format'
import type { PersonalCoach, PersonalCoachChange, PersonalCoachReview, PostRunNote, PrivateSession, PrivateStep, SessionEdit, WeeklyProposal } from '../../lib/types'
import { ApiError } from '../../lib/api-client'

const VERDICT: Record<PersonalCoachReview['verdict'], string> = {
  Ease: 'Ease off next week',
  Hold: 'Holding steady',
  Progress: 'Keep building consistently',
}

type Answer = (weekStart: string, accept: boolean) => Promise<void>
type Undo = (weekStart: string) => Promise<void>

const SOURCE: Record<string, string> = {
  provider_used: 'Designed with your AI coach and checked against Taperday’s training rules.',
  rules_only: 'Made by Taperday’s training rules.',
}

function source(proposal: WeeklyProposal): string {
  return SOURCE[proposal.providerOutcome ?? 'rules_only'] ?? 'Your AI coach wasn’t used this week, so Taperday’s training rules made this.'
}

function stepText(step: PrivateStep, units: Units): string {
  if (step.kind === 'Repeat') return `${step.times} × (${step.steps.map(inner => stepText(inner, units)).join(', then ')})`
  const amount = step.distanceKm != null ? formatDistance(step.distanceKm, units) : `${Math.round((step.durationSeconds ?? 0) / 60)} min`
  const pace = step.fastestSecondsPerKm != null && step.slowestSecondsPerKm != null ? ` at ${formatPaceRange(step.fastestSecondsPerKm, step.slowestSecondsPerKm, units)}` : ''
  return `${amount}${pace}${step.effort ? ` (${step.effort})` : ''}`
}

function sessionText(session: PrivateSession, units: Units): string {
  if (session.type === 'Strength') return `${session.title}, ${session.sets != null ? `${session.sets} sets, ` : ''}${session.durationMinutes} min${session.reducedLoad ? ', reduced load' : ''}`
  const km = session.steps.reduce(function total(sum: number, step: PrivateStep): number {
    return sum + (step.kind === 'Repeat' ? step.times * step.steps.reduce(total, 0) : step.distanceKm ?? 0)
  }, 0)
  return `${session.title}, ${formatDistance(Math.round(km * 10) / 10, units)}`
}

/** The week's changes, one line per session, old then new; the new steps unfold for the watch. */
function Diff({ edits, units, onWatch = [], stale = false }: { edits: SessionEdit[]; units: Units; onWatch?: string[]; stale?: boolean }) {
  return (
    <ul className="personal-coach-diff">
      {edits.map(edit => (
        <li key={edit.sessionId}>
          <strong>{formatDate(edit.movedTo ?? edit.before.date)}:</strong> {sessionText(edit.before, units)} → {edit.after.date !== edit.before.date && `moved to ${formatDate(edit.after.date)}: `}{sessionText(edit.after, units)}
          {onWatch.includes(edit.sessionId) && (
            <p className="field-help" role="note">{stale ? 'Your watch still has the old version: download this run again.' : 'Already on your watch: download it again after accepting.'}</p>
          )}
          {edit.after.type !== 'Strength' && edit.after.steps.length > 0 && (
            <details>
              <summary>New steps</summary>
              <ol>{edit.after.steps.map((step, i) => <li key={i}>{stepText(step, units)}</li>)}</ol>
            </details>
          )}
        </li>
      ))}
    </ul>
  )
}

function clock(seconds: number): string {
  const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = Math.round(seconds % 60)
  return `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
}

/** The goal, the estimate and what's missing, kept apart: a test pace is a workout, never a new goal. */
function Outlook({ proposal, units }: { proposal: WeeklyProposal; units: Units }) {
  const { goal } = proposal
  return (
    <div className="personal-coach-outlook">
      <p>
        Race goal {clock(goal.goalSeconds)}.
        {goal.estimateFastSeconds != null && goal.estimateSlowSeconds != null
          ? ` Your evidence suggests ${clock(goal.estimateFastSeconds)}–${clock(goal.estimateSlowSeconds)} (${goal.confidence} confidence).`
          : ' Not enough timed evidence yet for an estimate.'}
      </p>
      {goal.testPaceSecondsPerKm != null && (
        <p className="field-help">Worth testing in a controlled workout: {formatPaceRange(goal.testPaceSecondsPerKm, goal.testPaceSecondsPerKm, units)}. Your goal stays as it is.</p>
      )}
      {goal.gaps.length > 0 && <ul>{goal.gaps.map(gap => <li key={gap}>{gap}</li>)}</ul>}
    </div>
  )
}

function WeeklySuggestion({ coach, proposal, units, onAnswer }: { coach: PersonalCoach; proposal: WeeklyProposal; units: Units; onAnswer?: Answer }) {
  const [busy, setBusy] = useState(false)
  const [choice, setChoice] = useState<boolean | null>(null)
  const [failed, setFailed] = useState<string | null>(null)
  const suggestion = coach.suggestion!
  const respond = async (accept: boolean) => {
    if (!onAnswer) return
    setBusy(true); setChoice(accept); setFailed(null)
    try { await onAnswer(suggestion.weekStart, accept) }
    catch (reason) { setFailed(reason instanceof ApiError && reason.status === 409 ? reason.message : 'That didn’t save. Try again in a moment.') }
    finally { setBusy(false) }
  }
  const week = formatDate(suggestion.forWeek, 'dayMonth')
  return (
    <div className="personal-coach-suggestion">
      <h3>Next week</h3>
      <p><strong>{suggestion.summary}</strong></p>
      {proposal.rationale.slice(0, 3).map(line => <p key={line}>{line}</p>)}
      <Outlook proposal={proposal} units={units} />
      <details>
        <summary>What changes ({proposal.edits.length})</summary>
        <Diff edits={proposal.edits} units={units} onWatch={suggestion.onWatch} />
      </details>
      {proposal.uncertainty.map(line => <p className="field-help" key={line}>{line}</p>)}
      <p className="field-help">{source(proposal)}</p>
      {suggestion.status === 'Accepted' && <p><strong>Accepted for the week of {week}.</strong></p>}
      {suggestion.status === 'Declined' && <p>You kept your plan as written for the week of {week}.</p>}
      {suggestion.status === 'Expired' && <p className="field-help">This recommendation for the week of {week} wasn’t used. Your plan stayed as written.</p>}
      {suggestion.status === 'Pending' && (
        <>
          <p className="field-help">Nothing changes unless you accept. Accepting changes every session listed, together.</p>
          <div className="submit-row">
            <button type="button" className="button" disabled={busy || !onAnswer} aria-busy={busy && choice === true} onClick={() => void respond(true)}>{busy && choice === true ? 'Accepting…' : 'Accept changes'}</button>
            <button type="button" className="button button-quiet" disabled={busy || !onAnswer} aria-busy={busy && choice === false} onClick={() => void respond(false)}>Keep current plan</button>
          </div>
        </>
      )}
      {failed && <p role="alert">{failed}</p>}
    </div>
  )
}

/** Quick feedback on the latest run, from the runner's own answers and any upload. Provisional until Sunday. */
function AfterRun({ note }: { note: PostRunNote }) {
  const time = new Date(note.at).toLocaleString('en-GB', { weekday: 'short', hour: '2-digit', minute: '2-digit' })
  return (
    <div className="personal-coach-after-run">
      <h3>After your run</h3>
      <ul>{note.lines.map(line => <li key={line}>{line}</li>)}</ul>
      <p>{note.nextWeek}</p>
      <p className="field-help">From your check-in, updated {time}. Provisional: Sunday’s review decides any change.</p>
    </div>
  )
}

function History({ changes, units, onUndo }: { changes: PersonalCoachChange[]; units: Units; onUndo?: Undo }) {
  const [busy, setBusy] = useState<string | null>(null)
  const [failed, setFailed] = useState<string | null>(null)
  const undo = async (weekStart: string) => {
    if (!onUndo) return
    setBusy(weekStart); setFailed(null)
    try { await onUndo(weekStart) }
    catch (reason) { setFailed(reason instanceof ApiError && reason.status === 409 ? reason.message : 'That didn’t undo. Try again in a moment.') }
    finally { setBusy(null) }
  }
  return (
    <details>
      <summary>Coach changes in your plan ({changes.length})</summary>
      <ul>
        {changes.map(change => (
          <li key={`${change.weekStart}-${change.kind}`}>
            Week of {change.weekStart}: {change.summary}
            {change.undoneAt && <> <em>Undone.</em></>}
            {change.edits && change.edits.length > 0 && <Diff edits={change.edits} units={units} onWatch={change.onWatch} stale />}
            {change.undoable && !change.undoneAt && onUndo && (
              <button type="button" className="button button-quiet" disabled={busy !== null} aria-busy={busy === change.weekStart} onClick={() => void undo(change.weekStart)}>{busy === change.weekStart ? 'Undoing…' : 'Undo these changes'}</button>
            )}
          </li>
        ))}
      </ul>
      {failed && <p role="alert">{failed}</p>}
    </details>
  )
}

function duration(seconds: number): string {
  const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = Math.round(seconds % 60)
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`
}

function Suggestion({ coach, units, onAnswer }: { coach: PersonalCoach; units: Units; onAnswer?: Answer }) {
  const [busy, setBusy] = useState(false)
  const [choice, setChoice] = useState<boolean | null>(null)
  const [failed, setFailed] = useState<string | null>(null)
  const review = coach.latest!
  const suggestion = coach.suggestion
  if (suggestion?.kind === 'WeeklyPlan' && suggestion.proposal) return <WeeklySuggestion coach={coach} proposal={suggestion.proposal} units={units} onAnswer={onAnswer} />
  // Reviews from before suggestions existed changed the plan themselves: say what they did.
  if (!suggestion) return <p>{review.change.kind === 'None' ? 'Keep next week as planned.' : review.change.summary}</p>
  const week = formatDate(suggestion.forWeek, 'dayMonth')
  if (suggestion.status === 'Accepted') return <p><strong>Accepted for the week of {week}:</strong> {suggestion.summary}</p>
  if (suggestion.status === 'Declined') return <p>You kept your plan as written for the week of {week}.</p>
  if (suggestion.status === 'Expired') return <p className="field-help">The suggestion for the week of {week} wasn’t used. Your plan stayed as written.</p>
  const respond = async (accept: boolean) => {
    if (!onAnswer) return
    setBusy(true); setChoice(accept); setFailed(null)
    try { await onAnswer(suggestion.weekStart, accept) }
    catch (reason) { setFailed(reason instanceof ApiError && reason.status === 409 ? reason.message : 'That didn’t save. Try again in a moment.') }
    finally { setBusy(false) }
  }
  return (
    <div className="personal-coach-suggestion">
      <p><strong>{suggestion.status === 'NeedsReview' ? 'Review needed' : `Suggested for the week of ${week}`}:</strong> {suggestion.summary}</p>
      {suggestion.edits && suggestion.edits.length > 0 && (
        <details>
          <summary>What changes ({suggestion.edits.length})</summary>
          <Diff edits={suggestion.edits} units={units} onWatch={suggestion.onWatch} />
        </details>
      )}
      <p className="field-help">Nothing changes unless you accept.</p>
      <div className="submit-row">
        {suggestion.status !== 'NeedsReview' && <button type="button" className="button" disabled={busy || !onAnswer} aria-busy={busy && choice === true} onClick={() => void respond(true)}>Accept change</button>}
        <button type="button" className="button button-quiet" disabled={busy || !onAnswer} aria-busy={busy && choice === false} onClick={() => void respond(false)}>Keep my plan</button>
      </div>
      {failed && <p role="alert">{failed}</p>}
    </div>
  )
}

/** The personal coach's week on Home: its call, what the week showed, and its suggestion for the coming week. */
export function PersonalCoachCard({ coach, units = 'km', onAnswer, onUndo }: { coach: PersonalCoach; units?: Units; onAnswer?: Answer; onUndo?: Undo }) {
  const review = coach.latest
  if (!review) return null
  const watch = [...review.easeSignals, ...review.flags].slice(0, 4)
  const { signals } = review
  const matched = signals.runsMatched ?? signals.runsDone
  const end = addDays(review.weekStart, 6)
  const trial = review.timeTrial
  return (
    <section className="panel home-card personal-coach" aria-labelledby="personal-coach-heading">
      <h2 id="personal-coach-heading" className="home-card-heading">Your coach’s week</h2>
      <p className="field-help">Reviewed: {formatDate(review.weekStart, 'dayMonth')}–{formatDate(end, 'dayMonth')} {formatDate(end, 'year')}</p>
      {coach.afterRun && <AfterRun note={coach.afterRun} />}
      <p><strong>{VERDICT[review.verdict]}.</strong> Based on the Garmin data available for that week and any check-ins you saved.</p>
      <Suggestion coach={coach} units={units} onAnswer={onAnswer} />
      <p className="field-help">Garmin recorded {formatDistance(signals.doneKm, units)} across the whole week. Matched plan sessions: {matched} of {signals.runsPlanned} ({formatDistance(signals.plannedKm, units)} scheduled).</p>
      {matched < signals.runsPlanned && <p className="field-help">Unmatched sessions need confirmation. Garmin matching is separate from your saved check-ins.</p>}
      {review.evidenceNotes?.map(note => <p className="field-help" key={note}>{note}</p>)}
      {trial && (
        <p>Time trial: {trial.metres / 1000} km in {duration(trial.seconds)}, which predicts about {trial.predictedRaceSeconds && trial.raceKm
          ? `${duration(trial.predictedRaceSeconds)} for your race`
          : `${duration(trial.predictedHalfSeconds)} for a flat half`}.</p>
      )}
      {watch.length > 0 && <><h3>Worth noting</h3><ul>{watch.map(item => <li key={item}>{item}</li>)}</ul></>}
      {watch.some(item => item.includes('bpm')) && <p className="field-help">Heart-rate guides are estimated from your maximum heart rate. Use them with how the run felt.</p>}
      {review.wins.length > 0 && <><h3>Good</h3><ul>{review.wins.slice(0, 2).map(item => <li key={item}>{item}</li>)}</ul></>}
      {coach.changes.length > 0 && <History changes={coach.changes} units={units} onUndo={onUndo} />}
    </section>
  )
}
