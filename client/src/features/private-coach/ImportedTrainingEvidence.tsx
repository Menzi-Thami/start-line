import { useState } from 'react'
import { count } from '../../lib/plural'
import { formatDate, formatDistance, formatDuration, type Units } from '../../lib/format'
import type { PrivateRecordingCandidate, PrivateTrainingSnapshot } from '../../lib/types'
import { PoweredByStrava, ViewOnStrava } from '../sync/StravaBrand'
import './imported-training.css'

const ADVICE: Record<string, string> = {
  KeepSteady: 'Keep training steady', HoldIntensity: 'Hold intensity for now',
  ReviewRecovery: 'Review recovery before adding work', ReviewProgression: 'Consider reviewing a small progression',
}

export function ImportedTrainingEvidence({ training, units, busy, onFeedback, onClear }: {
  training: PrivateTrainingSnapshot; units: Units; busy: boolean
  onFeedback: (activityId: string, hardEffort: boolean, effort: number | null) => void
  onClear: (activityId: string) => void
}) {
  const row = (run: PrivateRecordingCandidate) => <RecordingEvidence key={run.activityId} run={run} units={units} busy={busy} onFeedback={onFeedback} onClear={onClear} />
  return <div className="imported-training">
    <h3 tabIndex={-1}>Your available training</h3>
    <p className="field-help">{formatDate(training.from)}–{formatDate(training.through)} · {count(training.stravaRuns, 'Strava recording')} · {count(training.uploads, 'upload')}. {training.stravaStatus === 'NeedsReconnect' ? 'Reconnect Strava in Account to refresh its recordings.' : training.stravaStatus === 'NotConnected' ? 'Connect Strava in Account to review synced runs automatically.' : 'Synced recordings are reviewed automatically while available.'}</p>
    <dl className="imported-training-facts">
      <div><dt>Recorded distance</dt><dd>{formatDistance(training.distanceKm, units)}</dd></div>
      <div><dt>Longest run</dt><dd>{formatDistance(training.longestRunKm, units)}</dd></div>
      <div><dt>Typical complete week</dt><dd>{formatDistance(training.typicalWeeklyKm, units)}</dd></div>
      <div><dt>Assessed quality sessions</dt><dd>{training.qualityRuns}</dd></div>
    </dl>
    <p><strong>{ADVICE[training.advice] ?? 'Review the available evidence'}</strong></p>
    <p className="field-help">This is advice, not an applied change. {count(training.ratedRuns, 'run')} with your effort feedback. {count(training.heartRateRuns, 'run')} with heart-rate readings{training.medianEasyDriftPercent != null ? `; median easy-run drift ${training.medianEasyDriftPercent}%` : ''}. Heart rate alone does not establish fatigue or race pace.</p>
    <details><summary>How this assessment was made</summary><ul>{training.reasons.map(reason => <li key={reason}>{reason}</li>)}</ul></details>
    {training.stravaRuns > 0 && <PoweredByStrava />}
    <h4>Recorded efforts</h4>
    <p className="field-help">Dates, distance and elapsed time come from your recordings. Declare a hard result only when the whole recording was a continuous hard effort without warm-up or cool-down. Easy runs still inform endurance and consistency.</p>
    {training.recordings.length === 0 && <p>No suitable recordings are currently available here. Missing data does not mean you missed training. You can connect or check Strava in Account, upload a recording, or add a timed result manually below.</p>}
    {training.recordings.slice(0, 6).map(row)}
    {training.recordings.length > 6 && <details><summary>More recordings ({training.recordings.length - 6})</summary>{training.recordings.slice(6).map(row)}</details>}
  </div>
}

function RecordingEvidence({ run, units, busy, onFeedback, onClear }: {
  run: PrivateRecordingCandidate; units: Units; busy: boolean
  onFeedback: (activityId: string, hardEffort: boolean, effort: number | null) => void; onClear: (activityId: string) => void
}) {
  const [effort, setEffort] = useState(run.effort != null && run.effort >= 8 ? String(run.effort) : '')
  return <article className="imported-recording" aria-label={`${run.source} run on ${formatDate(run.date)}`}>
    <p><strong>{formatDate(run.date)} · {formatDistance(run.distanceKm, units)}</strong><br />{formatDuration(run.elapsedSeconds)} elapsed · {run.source === 'Strava' ? 'Strava' : 'Your upload'}{run.recordedOnGarmin ? ' · recorded on Garmin' : ''}{run.used ? ' · Included in projection' : run.trainingOnly ? ' · Training only' : ''}</p>
    {run.source === 'Strava' && run.viewUrl && <ViewOnStrava href={run.viewUrl} />}
    <p className="field-help">{run.reason}</p>
    {!run.used && !run.trainingOnly && run.canConfirm && <div className="imported-recording-actions">
      <label>Hard effort (8–10)<select value={effort} disabled={busy} onChange={event => setEffort(event.target.value)}><option value="">Choose effort</option><option value="8">8 · Very hard</option><option value="9">9 · Near my limit</option><option value="10">10 · All out</option></select></label>
      <button type="button" className="button button-quiet" disabled={busy || !effort} onClick={() => onFeedback(run.activityId, true, Number(effort))}>Use elapsed time as a hard result</button>
    </div>}
    <div className="imported-recording-judgement">
    {!run.trainingOnly && run.canConfirm && <button type="button" className="link-button" disabled={busy} onClick={() => onFeedback(run.activityId, false, null)}>Use as training only</button>}
    {run.hasFeedback && <button type="button" className="link-button" disabled={busy} onClick={() => onClear(run.activityId)}>Clear my classification</button>}
    </div>
  </article>
}
