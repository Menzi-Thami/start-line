import { sessionReview, trialKm, trialReview } from '../session-review'
import { useState } from 'react'
import { Runner } from '../../shared/Runner'
import { formatDate, formatDistance, formatDuration, formatPace, type Units } from '../../../lib/format'
import type { Activity, RunAnalysis, Split } from '../../../lib/types'
import { actualLine, distanceDifference, plannedLine } from '../activity-copy'
import { AnalysisUnavailable, FullAnalysis } from '../FullAnalysis'
import { RaceReviewCard } from '../RaceReviewCard'
import { RunRatingCard } from '../RunRatingCard'
import './run-analysis-highlights.css'

/** Presentation-only run analysis. Never substitutes mock data for recorded activity. */
export function RunSummaryHero({ run, units }: { run: Activity; units: Units }) {
  return (
    <section className="ra-hero" aria-label="Run summary">
      <div className="ra-hero-top">
        <div className="ra-distance">{formatDistance(run.distanceKm, units)}</div>
        <div className="ra-hero-runner"><Runner pose="sprint" size={40} /></div>
      </div>
      <dl className="ra-metrics">
        <div><dt>Moving time</dt><dd>{formatDuration(run.movingSeconds)}</dd></div>
        <div><dt>Average pace</dt><dd>{formatPace(run.paceSecondsPerKm, units)}</dd></div>
        {run.averageHeartRate != null && <div><dt>Avg heart rate</dt><dd>{run.averageHeartRate} <small>bpm</small></dd></div>}
      </dl>
      <details className="run-more">
        <summary>Time and elevation</summary>
        <dl className="ra-metrics">
          <div><dt>Elapsed time</dt><dd>{formatDuration(run.elapsedSeconds)}</dd></div>
          {run.elevationGainMetres != null && <div><dt>Elevation gain</dt><dd>{run.elevationGainMetres} <small>m</small></dd></div>}
        </dl>
        <p className="field-help ra-time-note">Pace uses moving time. Elapsed time includes stops.</p>
      </details>
    </section>
  )
}

export function PlanExecutionCard({ run, units, analysis = null, analysisFailed = false, onReadAgain = () => undefined, onOpenPlanDay, onOpenAccount }: {
  run: Activity
  units: Units
  /** Null while it loads, or when there isn't one: the recording still stands on its own. */
  analysis?: RunAnalysis | null
  analysisFailed?: boolean
  /** The runner said how their race ended, or asked again after a failure. */
  onReadAgain?: () => void
  onOpenPlanDay?: (date: string) => void
  onOpenAccount?: () => void
}) {
  const race = run.plan?.sessionType === 'Race' && run.plan.plannedKm > 0
  const km = trialKm(run)
  const trial = km && run.kind !== 'Other' ? trialReview(run, km, units) : null
  // The trial's own review says what to do next. Its rating adds the checks against the plan, once there are any.
  const rated = run.sessionAssessment != null && run.rating != null && run.rating.level !== 'NotRated'
  const lines = race || trial || run.kind === 'Other' ? [] : sessionReview(run, units, analysis)
  return (
    <>
    {trial ? <section className="ra-card" aria-label="Time trial review">
      <h3>{trial.result}</h3>
      {trial.evidence.map(line => <p key={line}>{line}</p>)}
      <p><strong>Next step</strong> · {trial.action}</p>
    </section> : null}
    {trial ? rated && <RunRatingCard run={run} assessment={run.sessionAssessment} units={units} trial />
      : race ? <RaceReviewCard run={run} analysis={analysis} units={units} onAnswered={onReadAgain} />
      : <RunRatingCard run={run} assessment={run.sessionAssessment} units={units} onOpenAccount={onOpenAccount} />}
    {lines.length > 0 && <section className="ra-card" aria-label="Workout review">
      <h3>Workout review</h3>
      {lines.map(line => <p key={line}>{line}</p>)}
    </section>}
    {analysis && <FullAnalysis run={run} analysis={analysis} units={units} />}
    {analysisFailed && <AnalysisUnavailable onRetry={onReadAgain} />}
    {run.plan && !race && <section className="ra-card ra-plan" aria-labelledby="ra-plan-title">
      <div className="ra-heading"><span className="ra-heading-icon" aria-hidden="true">◎</span><h3 id="ra-plan-title">{trial ? 'Whole session vs plan' : 'Plan vs actual'}</h3></div>
      <div className="ra-plan-grid">
        <dl>
          <div><dt>Prescribed</dt><dd>{plannedLine(run.plan, units)}</dd></div>
          <div><dt>You ran</dt><dd>{actualLine(run.plan, units)}</dd></div>
          <div><dt>Distance difference</dt><dd>{distanceDifference(run.plan, units)}</dd></div>
          {run.plan.goalPaceSecondsPerKm != null && <div><dt>Race goal pace</dt><dd>{formatPace(run.plan.goalPaceSecondsPerKm, units)}</dd></div>}
        </dl>
      </div>
      {run.plan.nextTitle && run.plan.nextDate && <p>Next up: {run.plan.nextTitle}, {formatDate(run.plan.nextDate, 'long')}.</p>}
      {onOpenPlanDay && <button type="button" className="link-button" onClick={() => onOpenPlanDay(run.localDate)}>Open training day →</button>}
    </section>}
    </>
  )
}

function validSplit(split: Split) {
  return Number.isFinite(split.paceSecondsPerKm) && split.paceSecondsPerKm > 0
    && Number.isFinite(split.distanceKm) && split.distanceKm > 0
}

/** Longer bars represent higher speed; a partial split is not ranked with full kilometres. */
export function PaceSplitsVisual({ splits, units }: { splits: readonly Split[]; units: Units }) {
  const [selected, setSelected] = useState<number | null>(null)
  const valid = splits.filter(validSplit)
  const full = valid.filter(s => s.distanceKm >= 0.995 && s.distanceKm <= 1.005)
  const fastest = full.length ? full.reduce((a, b) => a.paceSecondsPerKm <= b.paceSecondsPerKm ? a : b) : null
  const maxSpeed = Math.max(...valid.map(s => 1 / s.paceSecondsPerKm), 0)
  if (!valid.length) return <section className="ra-card"><h3>Your pace splits</h3><p className="field-help">No recorded splits for this run.</p></section>
  return (
    <section className="ra-card ra-splits" aria-labelledby="ra-splits-title">
      <div className="ra-heading ra-splits-header">
        <h3 id="ra-splits-title">Your pace splits</h3>
        {fastest && <span className="ra-fastest">⚡ Fastest: KM {fastest.number} · {formatPace(fastest.paceSecondsPerKm, units)}</span>}
      </div>
      <div className="ra-splits-label" aria-hidden="true"><span>KM</span><span>Pace ({units === 'mi' ? '/mi' : '/km'})</span></div>
      <div className="ra-split-list">
        {valid.map(split => {
          const fastestFull = fastest === split
          const width = Math.min(100, (1 / split.paceSecondsPerKm) / maxSpeed * 100)
          const partial = Math.abs(split.distanceKm - 1) > 0.005
          return (
            <div key={split.number} className="ra-split-item">
              <button type="button" className={'ra-split-row' + (fastestFull ? ' ra-split-best' : '')}
                onClick={() => setSelected(s => s === split.number ? null : split.number)}
                aria-expanded={selected === split.number}
                >
                <span className="ra-split-number"><span className="visually-hidden">Kilometre</span>{' '}{partial ? split.distanceKm.toFixed(2) : split.number}{' '}</span>
                <span className="ra-split-track"><span className="ra-split-fill" style={{ width: width + '%' }}><span><span className="visually-hidden">pace</span>{' '}{formatPace(split.paceSecondsPerKm, units)}{partial && <span className="visually-hidden"> partial split</span>}</span></span></span>
              </button>
              {selected === split.number && <div className="ra-split-detail">
                {split.distanceKm.toFixed(2)} km · {formatDuration(split.movingSeconds)} moving · {split.averageHeartRate != null ? split.averageHeartRate + ' bpm' : 'Heart rate unavailable'}
              </div>}
            </div>
          )
        })}
      </div>
    </section>
  )
}
