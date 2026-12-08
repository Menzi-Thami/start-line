import { addDays, formatDate, formatDistance, type Units } from '../../lib/format'
import type { PersonalCoach, PersonalCoachReview } from '../../lib/types'

const VERDICT: Record<PersonalCoachReview['verdict'], string> = {
  Ease: 'Easing off this week',
  Hold: 'Holding steady',
  Progress: 'Keep building consistently',
}

function duration(seconds: number): string {
  const h = Math.floor(seconds / 3600), m = Math.floor((seconds % 3600) / 60), s = Math.round(seconds % 60)
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`
}

/** The personal coach's week on Home: its call, what the week showed, and what (if anything) it changed. */
export function PersonalCoachCard({ coach, units = 'km' }: { coach: PersonalCoach; units?: Units }) {
  const review = coach.latest
  if (!review) return null
  const watch = [...review.easeSignals, ...review.flags].slice(0, 4)
  const { signals } = review
  const matched = signals.runsMatched ?? signals.runsDone
  const end = addDays(review.weekStart, 6)
  return (
    <section className="panel home-card personal-coach" aria-labelledby="personal-coach-heading">
      <h2 id="personal-coach-heading" className="home-card-heading">Your coach’s week</h2>
      <p className="field-help">Reviewed: {formatDate(review.weekStart, 'dayMonth')}–{formatDate(end, 'dayMonth')} {formatDate(end, 'year')}</p>
      <p><strong>{VERDICT[review.verdict]}.</strong> {review.change.kind === 'None' ? 'Based on the Garmin data available for that week.' : review.change.summary}</p>
      <p className="field-help">Garmin recorded {formatDistance(signals.doneKm, units)} across the whole week. Matched plan sessions: {matched} of {signals.runsPlanned} ({formatDistance(signals.plannedKm, units)} scheduled).</p>
      {matched < signals.runsPlanned && <p className="field-help">Unmatched sessions need confirmation. Garmin matching is separate from your saved check-ins.</p>}
      {review.evidenceNotes?.map(note => <p className="field-help" key={note}>{note}</p>)}
      {review.timeTrial && (
        <p>Time trial: {review.timeTrial.metres / 1000} km in {duration(review.timeTrial.seconds)}, which predicts about {duration(review.timeTrial.predictedHalfSeconds)} for a flat half.</p>
      )}
      {watch.length > 0 && <><h3>Worth noting</h3><ul>{watch.map(item => <li key={item}>{item}</li>)}</ul></>}
      {watch.some(item => item.includes('bpm')) && <p className="field-help">Heart-rate guides are estimated from your maximum heart rate. Use them with how the run felt.</p>}
      {review.wins.length > 0 && <><h3>Good</h3><ul>{review.wins.slice(0, 2).map(item => <li key={item}>{item}</li>)}</ul></>}
      {coach.changes.length > 0 && (
        <details>
          <summary>Changes your coach has made ({coach.changes.length})</summary>
          <ul>{coach.changes.map(change => <li key={`${change.weekStart}-${change.kind}`}>Week of {change.weekStart}: {change.summary}</li>)}</ul>
        </details>
      )}
    </section>
  )
}
