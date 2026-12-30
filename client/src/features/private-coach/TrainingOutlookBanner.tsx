import { useId, useState } from 'react'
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
export function TrainingOutlookBanner({ planId, outlook, training, onManageEvidence, inPlan = false }: { planId?: string; outlook: PrivateTrainingOutlook; training?: PrivateTrainingSnapshot | null; onManageEvidence?: () => void; inPlan?: boolean }) {
  const headingId = useId()
  const hasEstimate = outlook.status === 'Estimate' && outlook.evidenceCount > 0 &&
    validSeconds(outlook.lowerSeconds) && validSeconds(outlook.upperSeconds) && validSeconds(outlook.centralSeconds) &&
    outlook.lowerSeconds <= outlook.centralSeconds && outlook.centralSeconds <= outlook.upperSeconds
  const reference = training?.paceReference
  const showReference = !hasEstimate && reference && validSeconds(reference.equivalentSeconds) && validSeconds(reference.elapsedSeconds)
  const date = resultDate(outlook.latestResultDate)
  const range = hasEstimate ? `${formatDuration(outlook.lowerSeconds!)}–${formatDuration(outlook.upperSeconds!)}` : null

  return <section className="training-outlook" aria-labelledby={headingId}>
    <div className="training-outlook-main">
      <div>
        <h2 id={headingId}>Your training outlook</h2>
        {hasEstimate ? <><p className="training-outlook-estimate"><span>{outlook.projectionOnly ? 'Provisional speed projection' : 'Current estimate'}</span><strong>About {formatDuration(outlook.centralSeconds!)}</strong></p><p className="training-outlook-range">Planning range {range}</p></> :
          showReference ? <TrainingReference reference={reference} /> :
          <p className="training-outlook-empty">No current race-time estimate yet</p>}
      </div>
      <div className="training-outlook-goal">
        {planId ? <RaceAim planId={planId} target={formatDuration(outlook.goalSeconds)} /> : <p>Goal <strong>{formatDuration(outlook.goalSeconds)}</strong></p>}
        {hasEstimate && <p>{outlook.projectionOnly ? 'Race-distance readiness is uncertain' : planId ? `Training target · ${GOAL_READ[outlook.goalVerdict]}` : GOAL_READ[outlook.goalVerdict]}</p>}
      </div>
    </div>
    {!showReference && <p className="training-outlook-evidence">
      {hasEstimate ? `${outlook.confidence === 'Unknown' ? 'Confidence unknown' : `${outlook.confidence} confidence`} · ${count(outlook.evidenceCount, 'timed result')}` : 'Not enough timed evidence for an estimate'}
      {hasEstimate && date && <> · Latest result <time dateTime={date}>{formatDate(date, 'dayMonth')} {formatDate(date, 'year')}</time></>}
    </p>}
    {training && training.runs > 0 && <p className="training-outlook-evidence">{training.runs} runs · Longest {training.longestRunKm} km · {training.completeWeeks ? `Typical week ${training.typicalWeeklyKm} km` : 'Building weekly history'}</p>}
    {training && training.stravaRuns > 0 && <PoweredByStrava />}
    {!training && !hasEstimate && outlook.evidenceRequirement && <p className="training-outlook-evidence">{outlook.evidenceRequirement}</p>}
    <details className="training-outlook-why">
      <summary>Why this outlook</summary>
    {training && <p className="training-outlook-evidence">Reviewed {count(training.runs, 'available run')} · {training.stravaRuns} from Strava · {training.qualityRuns} with assessed work. Training changes need your approval.</p>}
    {training && !hasEstimate && outlook.evidenceRequirement && <p className="training-outlook-evidence">{outlook.evidenceRequirement}</p>}


      {outlook.summary && <p>{outlook.summary}</p>}
      {outlook.reasons.length > 0 && <ul>{outlook.reasons.map((reason, index) => <li key={`${index}-${reason}`}>{reason}</li>)}</ul>}
    </details>
    {(training || !hasEstimate) && onManageEvidence && <button type="button" className="link-button" onClick={onManageEvidence}>{training ? inPlan ? 'Review run evidence' : 'Review run evidence in Plan' : inPlan ? 'Add a timed result' : 'Review timed evidence in Plan'}</button>}
  </section>
}

export function TrainingReference({ reference }: { reference: NonNullable<PrivateTrainingSnapshot['paceReference']> }) {
  return <>
    <p className="training-outlook-estimate"><span>Training equivalent · Low confidence</span>
      <strong>{formatDuration(reference.equivalentSeconds)}</strong></p>
    <p className="training-outlook-range">From {Number(reference.distanceKm.toFixed(2))} km in {formatDuration(reference.elapsedSeconds)} on {formatDate(reference.date, 'dayMonth')}. Effort and endurance are uncertain. This is not a race forecast.</p>
  </>
}

export function RaceAim({ planId, target }: { planId: string; target: string }) {
  const key = 'taperday:race-aim:' + planId
  const [aim, setAim] = useState(() => {
    try { return localStorage.getItem(key) ?? '' } catch { return '' }
  })
  const [failed, setFailed] = useState(false)
  return <>
    {aim && <p>Race goal <strong>Sub {aim}</strong></p>}
    <p>Training target <strong>{target}</strong></p>
    <details>
      <summary>{aim ? 'Edit race goal' : 'Set race goal'}</summary>
      <form onSubmit={event => {
        event.preventDefault()
        const value = String(new FormData(event.currentTarget).get('aim') ?? '').trim()
        try {
          if (value) localStorage.setItem(key, value)
          else localStorage.removeItem(key)
          setAim(value)
          setFailed(false)
          event.currentTarget.closest('details')?.removeAttribute('open')
        } catch { setFailed(true) }
      }}>
        <label>Finish under (h:mm:ss)
          <input name="aim" defaultValue={aim} placeholder="3:45:00" pattern="(?!0+:00:00)[0-9]{1,2}:[0-5][0-9]:[0-5][0-9]" />
        </label>
        <p>Saved on this device for this plan. Leave blank to clear. Training paces stay unchanged.</p>
        <button type="submit">Save race goal</button>
        {failed && <p role="alert">This device could not save your goal.</p>}
      </form>
    </details>
  </>
}
