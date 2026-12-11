import { useState } from 'react'
import { addDays, formatDate, formatDistance, type Units } from '../../lib/format'
import type { PersonalCoach, PersonalCoachReview } from '../../lib/types'
import { ApiError } from '../../lib/api-client'

const VERDICT: Record<PersonalCoachReview['verdict'], string> = {
  Ease: 'Ease off next week',
  Hold: 'Holding steady',
  Progress: 'Keep building consistently',
}

type Answer = (weekStart: string, accept: boolean) => Promise<void>

function duration(seconds: number): string {
  const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = Math.round(seconds % 60)
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`
}

function Suggestion({ coach, onAnswer }: { coach: PersonalCoach; onAnswer?: Answer }) {
  const [busy, setBusy] = useState(false)
  const [failed, setFailed] = useState<string | null>(null)
  const review = coach.latest!
  const suggestion = coach.suggestion
  // Reviews from before suggestions existed changed the plan themselves: say what they did.
  if (!suggestion) return <p>{review.change.kind === 'None' ? 'Keep next week as planned.' : review.change.summary}</p>
  const week = formatDate(suggestion.forWeek, 'dayMonth')
  if (suggestion.status === 'Accepted') return <p><strong>Accepted for the week of {week}:</strong> {suggestion.summary}</p>
  if (suggestion.status === 'Declined') return <p>You kept your plan as written for the week of {week}.</p>
  if (suggestion.status === 'Expired') return <p className="field-help">The suggestion for the week of {week} wasn’t used. Your plan stayed as written.</p>
  const respond = async (accept: boolean) => {
    if (!onAnswer) return
    setBusy(true); setFailed(null)
    try { await onAnswer(suggestion.weekStart, accept) }
    catch (reason) { setFailed(reason instanceof ApiError && reason.status === 409 ? reason.message : 'That didn’t save. Try again in a moment.') }
    finally { setBusy(false) }
  }
  return (
    <div className="personal-coach-suggestion">
      <p><strong>{suggestion.status === 'NeedsReview' ? 'Review needed' : `Suggested for the week of ${week}`}:</strong> {suggestion.summary}</p>
      <p className="field-help">Nothing changes unless you accept.</p>
      <div className="submit-row">
        {suggestion.status !== 'NeedsReview' && <button type="button" className="button" disabled={busy || !onAnswer} onClick={() => void respond(true)}>Accept change</button>}
        <button type="button" className="button button-quiet" disabled={busy || !onAnswer} onClick={() => void respond(false)}>Keep my plan</button>
      </div>
      {failed && <p role="alert">{failed}</p>}
    </div>
  )
}

/** The personal coach's week on Home: its call, what the week showed, and its suggestion for the coming week. */
export function PersonalCoachCard({ coach, units = 'km', onAnswer }: { coach: PersonalCoach; units?: Units; onAnswer?: Answer }) {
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
      <p><strong>{VERDICT[review.verdict]}.</strong> Based on the Garmin data available for that week and any check-ins you saved.</p>
      <Suggestion coach={coach} onAnswer={onAnswer} />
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
      {coach.changes.length > 0 && (
        <details>
          <summary>Coach changes in your plan ({coach.changes.length})</summary>
          <ul>{coach.changes.map(change => <li key={`${change.weekStart}-${change.kind}`}>Week of {change.weekStart}: {change.summary}</li>)}</ul>
        </details>
      )}
    </section>
  )
}
