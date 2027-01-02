import type { Units } from '../../lib/format'
import type { Activity, RunRating, SessionAssessment } from '../../lib/types'
import { CHECK_LABEL, RATING_LABEL, checkLine, ratingWords } from './run-rating'
import { alignmentAdvice, COMPLETION, CONFIDENCE, EXECUTION } from './session-assessment'
import './run-rating.css'
import './workout-stages.css'

const PIPS: Record<RunRating['level'], number> = { NailedIt: 3, GoodRun: 2, OffPlan: 1, NotRated: 0 }
const NOT_RATED: RunRating = { level: 'NotRated', checks: [] }

/** How the run went: a rating, the checks behind it and one thing to take away. How hard it felt stays the runner's own answer. */
export function RunRatingCard({ run, assessment, units, onOpenAccount, trial = false }: {
  run: Activity
  assessment?: SessionAssessment | null
  units: Units
  onOpenAccount?: () => void
  /** Shown under a time trial's own review, which already gives the next step. */
  trial?: boolean
}) {
  // No current assessment (an expired copy or an older response): never show a rating without its evidence.
  const rating = assessment && run.rating ? run.rating : NOT_RATED
  const purpose = assessment?.purpose ?? 'Unstructured'
  const { headline, next } = ratingWords(rating, run, purpose)
  const relaxed = purpose === 'Easy' || purpose === 'EasyWithStrides' || purpose === 'LongRun'
  const needsMax = relaxed && rating.level !== 'NotRated' && run.heartRate != null && run.heartRate.maxHeartRateSetting == null
  return <section className="ra-card run-rating" data-level={rating.level} aria-labelledby="run-rating-title">
    <h3 id="run-rating-title">How it went</h3>
    {rating.level !== 'NotRated' && <p className="run-rating-level">
      <span className="run-rating-pips" aria-hidden="true">{[1, 2, 3].map(pip => <span key={pip} data-on={pip <= PIPS[rating.level]} />)}</span>
      <strong>{RATING_LABEL[rating.level]}</strong>
    </p>}
    <p className="run-rating-headline">{headline}</p>
    {rating.checks.length > 0 && <ul className="run-rating-checks">
      {rating.checks.map(check => <li key={check.kind} data-result={check.result}>
        <span className="run-rating-mark" role="img" aria-label={check.result === 'Good' ? 'Good' : 'One to watch'}>{check.result === 'Good' ? '✓' : '!'}</span>
        <span><strong>{CHECK_LABEL[check.kind]}</strong> {checkLine(check, run, purpose, units)}</span>
      </li>)}
    </ul>}
    {next && !trial && <p className="run-rating-next"><strong>{rating.level === 'NailedIt' ? 'Why it matters' : 'Next time'}</strong> {next}</p>}
    {needsMax && <p className="field-help">Add your max heart rate{' '}
      {onOpenAccount ? <button type="button" className="link-button" onClick={onOpenAccount}>in Account</button> : 'in Account'}{' '}
      and your runs get a heart rate check too.</p>}
    {assessment && run.plan && <details className="run-more">
      <summary>How this is worked out</summary>
      <p>Each run is checked against what your plan asked for. Every check good is “Nailed it”, one to watch is “Good run”, and more than that, or a run cut well short, is “Off plan”. Anything your watch didn’t record is left out, not marked down. How hard it felt is yours to say, in your check-in.</p>
      <dl className="session-assessment-facts">
        <div><dt>Completion</dt><dd>{COMPLETION[assessment.completion]}</dd></div>
        <div><dt>Execution</dt><dd>{EXECUTION[assessment.execution]}</dd></div>
        <div><dt>Confidence</dt><dd>{CONFIDENCE[assessment.confidence]}</dd></div>
      </dl>
      <p className="field-help">{alignmentAdvice(assessment, trial)}</p>
    </details>}
  </section>
}
