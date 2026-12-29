import { useId, useState, type FormEvent } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import { formatDistance, formatDuration, formatPace, formatPaceRange, toTimeSpan, type Units } from '../../lib/format'
import type { Activity, RunAnalysis } from '../../lib/types'
import { clockSeconds, formatClock, versusGoalWords } from '../journey/journey-model'
import type { RaceOutcome, SaveRaceResult } from '../journey/types'
import { distanceGap, paceBy, parseFinish, rangeGap } from './race-review'
import { factLine, focusLine, shiftLine } from './run-analysis-words'
import './run-analysis.css'

/** From this much of the distance, the recording's own clock may be offered as a finish time. It's only used when the runner says so. */
const WATCH_TIME_MIN_SHARE = 0.99

/** The race in numbers, then one question only the runner can answer: did you finish? Nothing here is a pass or a fail. */
export function RaceReviewCard({ run, analysis, units, onAnswered }: { run: Activity; analysis: RunAnalysis | null; units: Units; onAnswered: () => void }) {
  const plan = run.plan!
  const race = analysis?.race ?? null
  if (analysis && !race) return <section className="ra-card race-review" aria-labelledby="race-review-title">
    <h3 id="race-review-title">Race day</h3>
    <p>You recorded more than one run that day, so this one isn’t compared with the race.</p>
  </section>

  const gap = distanceGap(run.distanceKm, plan.plannedKm, units)
  const fastest = plan.targetFastestSecondsPerKm ?? plan.goalPaceSecondsPerKm
  const slowest = plan.targetSlowestSecondsPerKm ?? plan.goalPaceSecondsPerKm
  const paceOff = rangeGap(run.paceSecondsPerKm, fastest, slowest, units)
  const result = race?.result ?? null
  const finish = result?.outcome === 'Finished' ? formatClock(result.finishTime) ?? 'Finished' : result ? 'Didn’t finish' : 'Unconfirmed'
  const pacing = analysis?.analysis.facts.find(fact => fact.kind === 'EvenPace' || fact.kind === 'PaceVaried')
  // A watch time isn't measured against the goal: it may not cover the whole course.
  const versus = result && result.timeKind !== 'RecordedElapsed' && versusGoalWords(result)
  return <section className="ra-card race-review" aria-labelledby="race-review-title">
    <h3 id="race-review-title">Race review</h3>
    <dl className="race-review-numbers">
      <div><dt>Distance</dt><dd>{formatDistance(run.distanceKm, units)}<small>
        {Math.min(100, Math.round((run.distanceKm / plan.plannedKm) * 100))}% of {formatDistance(plan.plannedKm, units)}{gap < 0 ? `, ${Math.abs(gap)} ${units} short` : gap > 0 ? `, ${gap} ${units} over` : ''}</small></dd></div>
      <div><dt>Average pace</dt><dd>{formatPace(run.paceSecondsPerKm, units)}{fastest != null && slowest != null && <small>
        Target {formatPaceRange(fastest, slowest, units)}{paceOff == null ? '' : paceOff === 0 ? ', on target' : `, ${paceBy(paceOff, units)} ${paceOff > 0 ? 'slower' : 'quicker'}`}</small>}</dd></div>
      {/* Without the analysis we don't know what the runner answered, so nothing is said about their finish. */}
      {race && <div><dt>{result?.timeKind === 'RecordedElapsed' ? 'Watch time, not official' : 'Finish time'}</dt><dd>{finish}{race.goalSeconds != null && <small>Target {formatDuration(race.goalSeconds)}</small>}</dd></div>}
    </dl>
    {versus && <p>{versus}</p>}
    {race?.planId && <FinishAnswer key={result?.version ?? 'new'} run={run} race={race} planId={race.planId} units={units} onAnswered={onAnswered} />}
    {analysis && <>
      {analysis.analysis.shift
        ? <div className="race-review-point"><h4>Where your race changed</h4><p>{shiftLine(analysis.analysis.shift, units)}</p></div>
        : pacing && <div className="race-review-point"><h4>Your pacing</h4><p>{factLine(pacing, analysis.analysis, units)}</p></div>}
      <div className="race-review-point"><h4>What to work on</h4>
        <ul>{analysis.analysis.focus.slice(0, 2).map(kind => <li key={kind}><strong>{focusLine(kind).title}.</strong> {focusLine(kind).how}</li>)}</ul></div>
    </>}
  </section>
}

type Race = NonNullable<RunAnalysis['race']>

/** Saved as the plan's race result, the same one the runner's journey shows, so it's only ever answered once. */
function FinishAnswer({ run, race, planId, units, onAnswered }: { run: Activity; race: Race; planId: string; units: Units; onAnswered: () => void }) {
  const auth = useAuth()
  const id = useId()
  const { result } = race
  const [asking, setAsking] = useState(!result)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [time, setTime] = useState('')
  const shortRecording = distanceGap(run.distanceKm, race.plannedKm, units) < 0
  const canOfferTime = race.coveredShare >= WATCH_TIME_MIN_SHARE

  const save = async (outcome: RaceOutcome, answer: Partial<SaveRaceResult>) => {
    if (busy) return
    setBusy(true)
    setError(null)
    try {
      const token = await auth.getToken()
      if (!token) throw new Error('Your sign-in has expired. Sign in again to carry on.')
      await api.me.journey.saveRaceResult(token, planId, {
        outcome, raceDate: race.raceDate, finishTime: null, distanceKm: null, activityId: run.id, note: result?.note ?? null, expectedVersion: result?.version ?? null, ...answer,
      })
      onAnswered()
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'That didn’t save. Try again.')
    } finally {
      setBusy(false)
    }
  }
  const finished = () => save('Finished', !shortRecording ? { distanceKm: run.distanceKm } : {})
  const takeRecorded = () => save('Finished', { finishTime: toTimeSpan(run.elapsedSeconds), timeKind: 'RecordedElapsed', distanceKm: run.distanceKm })
  const official = (event: FormEvent) => {
    event.preventDefault()
    const seconds = parseFinish(time)
    if (seconds == null) { setError('Type your time as h:mm:ss, like 1:52:30.'); return }
    void save('Finished', { finishTime: toTimeSpan(seconds), timeKind: 'OfficialChip', distanceKm: result?.distanceKm ?? null })
  }

  if (asking) return <div className="race-review-ask" role="group" aria-labelledby={id}>
    <h4 id={id}>Did you finish the race?</h4>
    <p>{shortRecording ? 'Your recording is shorter than the planned distance. Did you cross the finish line?' : 'Your watch distance alone cannot confirm a finish.'}</p>
    <div className="race-review-answers">
      <button type="button" className="button" disabled={busy} onClick={() => void finished()}>I finished</button>
      <button type="button" className="button button-quiet" disabled={busy} onClick={() => void save('DidNotFinish', { distanceKm: run.distanceKm })}>I stopped early</button>
      {shortRecording && <button type="button" className="button button-quiet" disabled={busy} onClick={() => void save('Finished', {})}>I finished but my watch missed some of it</button>}
    </div>
    {error && <p className="field-error" role="alert">{error}</p>}
  </div>

  const needsTime = result?.outcome === 'Finished' && (clockSeconds(result.finishTime) == null || result.timeKind !== 'OfficialChip')
  return <div className="race-review-ask">
    <p>{result?.outcome !== 'Finished' ? 'You stopped early.' : !shortRecording ? 'You finished.' : `You finished. Your watch recorded ${formatDistance(run.distanceKm, units)} of it.`}{' '}
      <button type="button" className="link-button" onClick={() => setAsking(true)}>Change answer</button></p>
    {canOfferTime && result?.outcome === 'Finished' && clockSeconds(result.finishTime) == null && <div className="race-review-recorded">
      <p>Your watch recorded {formatDistance(run.distanceKm, units)} in {formatDuration(run.elapsedSeconds)}, stops included. It isn’t your official time.</p>
      <button type="button" className="button button-quiet" disabled={busy} onClick={() => void takeRecorded()}>Use {formatDuration(run.elapsedSeconds)} for now</button>
    </div>}
    {needsTime && <form onSubmit={official} className="race-review-time">
      <label htmlFor={id}>Your official time</label>
      <input id={id} value={time} onChange={event => setTime(event.target.value)} placeholder="1:52:30" autoComplete="off" />
      <button type="submit" className="button button-quiet" disabled={busy}>Save time</button>
    </form>}
    {error && <p className="field-error" role="alert">{error}</p>}
  </div>
}
