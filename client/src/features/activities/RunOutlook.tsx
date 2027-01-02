import type { CurrentPlan } from '../account/useCurrentPlan'
import { usePrivateCoachPilot } from '../private-coach/use-private-coach-pilot'
import { PerformanceOutlookCard } from '../private-coach/PerformanceOutlookCard'
import { formatDistance, formatDuration, formatPace, parseTimeSpan, type Units } from '../../lib/format'
import type { Activity } from '../../lib/types'
import { PoweredByStrava } from '../sync/StravaBrand'
import { paceOutlook, trialKm } from './session-review'

interface Props { plan: CurrentPlan; run: Activity; units: Units }

export function RunOutlook(props: Props) {
  const { plan, run, units } = props
  if (plan.isPrivate) return <PrivateOutlook {...props} />
  return <PerformanceOutlookCard planId={plan.id} refreshKey={run.id} units={units} />
}

function PrivateOutlook({ plan, run, units }: Props) {
  const { state, retry } = usePrivateCoachPilot(plan.id, run.id)
  if (state.kind === 'error') return <button className="link-button" onClick={retry}>Retry race outlook</button>
  if (state.kind !== 'ready') return null
  const { outlook, plan: training, importedTraining, raceAim, timeTrial, paceReview, paceReviewNote } = state.data
  const km = training.race.distanceKm
  if (!(km > 0)) return null
  const finish = (seconds: number) => formatDuration(seconds) + ' · ' + formatPace(seconds / km, units)
  const aim = raceAim ? parseTimeSpan(raceAim) : null
  const estimate = paceOutlook(outlook, km, units)
  const trial = timeTrial?.date === run.localDate && timeTrial.distanceKm === trialKm(run) ? timeTrial : null
  return <section className="ra-card" aria-label="Current race outlook">
    <h3>{training.category === 'Marathon' ? 'Marathon pace outlook' : training.race.name + ' outlook'}</h3>
    <p>Current goal · <strong>{finish(outlook.goalSeconds)}</strong></p>
    {aim != null && aim > 0 && aim !== outlook.goalSeconds && <p>Ambition · {finish(aim)}</p>}
    {estimate && <>
      <p>{estimate.label} · <strong>{estimate.finish}</strong> ({outlook.confidence.toLowerCase()} confidence)</p>
      <p>Pace range · {estimate.range}</p>
      {outlook.projectionOnly && <p>Endurance over the full race distance is still uncertain.</p>}
    </>}
    <p>{outlook.summary}</p>
    {outlook.reasons?.length > 0 && <details><summary>What shapes this outlook</summary>
      <ul>{outlook.reasons.map(reason => <li key={reason}>{reason}</li>)}</ul>
    </details>}
    {outlook.evidenceRequirement && <p>{outlook.evidenceRequirement}</p>}
    {importedTraining && <p className="field-help">Recent training · longest run {formatDistance(importedTraining.longestRunKm, units)} · typical week {formatDistance(importedTraining.typicalWeeklyKm, units)}</p>}
    {trial && <p>Coach benchmark for this date · {formatDuration(trial.elapsedSeconds)}. {trial.fasterPacesHeld && 'Faster training paces are on hold.'}</p>}
    {(paceReview?.reason || paceReviewNote) && <p>{paceReview?.reason || paceReviewNote}</p>}
    {importedTraining && importedTraining.stravaRuns > 0 && <PoweredByStrava />}
  </section>
}
