import { useId } from 'react'
import { formatDate, formatDuration } from '../../lib/format'
import { count } from '../../lib/plural'
import type { GoalVerdict, PrivateTrainingOutlook, PrivateTrainingSnapshot } from '../../lib/types'
import { PoweredByStrava } from '../sync/StravaBrand'
import './training-outlook.css'

const GOAL_READ: Record<GoalVerdict, string> = {
  NotAssessed: 'Goal not assessed',
  AheadOfGoal: 'Estimate ahead of goal',
  OnTrack: 'Goal looks realistic',
  Stretch: 'Goal is a stretch',
  AtRisk: 'Goal is at risk',
}

function validSeconds(value: number | null | undefined): value is number {
  return typeof value === 'number' && Number.isFinite(value) && value > 0
}

function resultDate(value: string | null | undefined): string | null {
  if (!value || !/^\d{4}-\d{2}-\d{2}$/.test(value)) return null
  const parsed = new Date(`${value}T00:00:00Z`)
  return Number.isFinite(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value ? value : null
}

/** A current estimate and the runner's chosen goal are separate facts. No timed evidence means no estimate. */
export function TrainingOutlookBanner({ outlook, training, onManageEvidence, inPlan = false }: { outlook: PrivateTrainingOutlook; training?: PrivateTrainingSnapshot | null; onManageEvidence?: () => void; inPlan?: boolean }) {
  const headingId = useId()
  const hasEstimate = outlook.status === 'Estimate' && outlook.evidenceCount > 0 &&
    validSeconds(outlook.lowerSeconds) && validSeconds(outlook.upperSeconds) && validSeconds(outlook.centralSeconds) &&
    outlook.lowerSeconds <= outlook.centralSeconds && outlook.centralSeconds <= outlook.upperSeconds
  const date = resultDate(outlook.latestResultDate)
  const range = hasEstimate ? `${formatDuration(outlook.lowerSeconds!)}–${formatDuration(outlook.upperSeconds!)}` : null

  return <section className="training-outlook" aria-labelledby={headingId}>
    <div className="training-outlook-main">
      <div>
        <h2 id={headingId}>Your training outlook</h2>
        {hasEstimate ? <><p className="training-outlook-estimate"><span>{outlook.projectionOnly ? 'Provisional speed projection' : 'Current estimate'}</span><strong>About {formatDuration(outlook.centralSeconds!)}</strong></p><p className="training-outlook-range">Planning range {range}</p></> :
          <p className="training-outlook-empty">No current race-time estimate yet</p>}
      </div>
      <div className="training-outlook-goal">
        <p>Goal <strong>{formatDuration(outlook.goalSeconds)}</strong></p>
        {hasEstimate && <p>{outlook.projectionOnly ? 'Race-distance readiness is uncertain' : GOAL_READ[outlook.goalVerdict]}</p>}
      </div>
    </div>
    <p className="training-outlook-evidence">
      {hasEstimate ? `${outlook.confidence === 'Unknown' ? 'Confidence unknown' : `${outlook.confidence} confidence`} · ${count(outlook.evidenceCount, 'timed result')}` : 'Not enough timed evidence for an estimate'}
      {hasEstimate && date && <> · Latest result <time dateTime={date}>{formatDate(date, 'dayMonth')} {formatDate(date, 'year')}</time></>}
    </p>
    {training && <p className="training-outlook-evidence">Reviewed {count(training.runs, 'available run')} · {training.stravaRuns} from Strava · {training.qualityRuns} with assessed work. Training changes need your approval.</p>}
    {training && training.stravaRuns > 0 && <PoweredByStrava />}
    {!hasEstimate && outlook.evidenceRequirement && <p className="training-outlook-evidence">{outlook.evidenceRequirement}</p>}
    {(training || !hasEstimate) && onManageEvidence && <button type="button" className="link-button" onClick={onManageEvidence}>{training ? inPlan ? 'Review run evidence' : 'Review run evidence in Plan' : inPlan ? 'Add a timed result' : 'Review timed evidence in Plan'}</button>}
    {(outlook.summary || outlook.reasons.length > 0) && <details className="training-outlook-why">
      <summary>Why this outlook</summary>
      {outlook.summary && <p>{outlook.summary}</p>}
      {outlook.reasons.length > 0 && <ul>{outlook.reasons.map((reason, index) => <li key={`${index}-${reason}`}>{reason}</li>)}</ul>}
    </details>}
  </section>
}
