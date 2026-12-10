import { formatDistance, formatDuration, formatPace, formatPaceRange, type Units } from '../../lib/format'
import type { SessionAssessment, WorkoutExecution } from '../../lib/types'
import './workout-stages.css'

type Stage = WorkoutExecution['stages'][number]
type StageAssessment = SessionAssessment['stages'][number]

const LABEL: Record<StageAssessment['purpose'], string> = {
  Main: 'Main running', Work: 'Work', Stride: 'Stride', Recovery: 'Recovery',
  WarmUp: 'Warm-up', CoolDown: 'Cool-down', Unknown: 'Running',
}
const OBSERVATION: Record<StageAssessment['observation'], string> = {
  WithinGuide: 'Within guide', AboveEasyGuide: 'Above easy guide', FasterThanGuide: 'Faster than guide',
  SlowerThanGuide: 'Slower than guide', NotPaceAssessed: 'Not pace-assessed', Unavailable: 'Not enough data',
}
const FALLBACK = { WarmUp: 'Warm-up', Run: 'Running', Recover: 'Recovery', CoolDown: 'Cool-down', Repeat: 'Repeat' }
/** Why a part has no comparison. Older API responses have no reason and keep the plain label. */
const LIMIT: Record<NonNullable<StageAssessment['limit']>, string> = {
  None: 'Not pace-assessed', SupportingPart: 'Not pace-assessed', NotCompared: 'Not pace-assessed',
  ShortEffort: 'Too short to compare', PartlyRecorded: 'Partly recorded', NoGuide: 'No pace guide',
  EffortOnly: 'Judged by effort', NoPace: 'No pace recorded',
}
const COMPARED: ReadonlySet<StageAssessment['observation']> = new Set(['WithinGuide', 'AboveEasyGuide', 'FasterThanGuide', 'SlowerThanGuide'])
const validGuide = (stage: Stage) => stage.fastestSecondsPerKm != null && stage.slowestSecondsPerKm != null
  && Number.isFinite(stage.fastestSecondsPerKm) && Number.isFinite(stage.slowestSecondsPerKm)
  && stage.fastestSecondsPerKm > 0 && stage.slowestSecondsPerKm >= stage.fastestSecondsPerKm

/** Prescription windows are estimates; covering a window cannot establish that the runner completed that rep. */
const coverageOf = (stage: Stage) => Number.isFinite(stage.coverage) ? Math.min(1, Math.max(0, stage.coverage)) : 0
const coverageLabel = (stage: Stage) => coverageOf(stage) >= .995 ? 'Recording covers this window'
  : coverageOf(stage) > 0 ? 'Recording partly covers this window' : 'No recording in this window'
const planned = (stage: Stage, units: Units) => stage.plannedMetres != null
  ? formatDistance(stage.plannedMetres / 1000, units) : formatDuration(stage.plannedSeconds ?? 0)

/** Observed values in estimated windows. Assessment policy comes from the shared session-specific API model. */
export function WorkoutStages({ execution, assessment, units }: {
  execution?: WorkoutExecution | null
  assessment?: SessionAssessment | null
  units: Units
}) {
  if (!execution?.stages.length) {
    return <section className="panel"><h3>Each part of the workout</h3><p>This run can’t be split into the workout’s parts: the recording doesn’t have the detail.</p></section>
  }
  return <section className="panel workout-stages" aria-label="Each part of the workout">
    <h3>Each part of the workout</h3>
    <p className="field-help">Estimated workout windows</p>
    <ol className="workout-strip" aria-hidden="true">
      {execution.stages.map(stage => <li key={stage.number} className={`strip-${stage.kind} strip-${coverageOf(stage) >= .995 ? 'done' : coverageOf(stage) > 0 ? 'part' : 'missed'}`}
        style={{ flexGrow: Math.max(stage.movingSeconds, stage.plannedSeconds ?? 0, 30) }} />)}
    </ol>
    <ol className="workout-stage-rows">{execution.stages.map(stage => {
      const result = assessment?.stages.find(item => item.number === stage.number)
      const support = stage.kind !== 'Run' || result?.purpose === 'Stride'
      // Old/missing assessments and supporting parts never inherit the retired generic pace grade.
      const compared = !support && result != null && COMPARED.has(result.observation)
      const observation = compared ? OBSERVATION[result.observation] : !support && result?.limit ? LIMIT[result.limit] : 'Not pace-assessed'
      const label = result ? result.purpose === 'Main' && (assessment?.purpose === 'Easy' || assessment?.purpose === 'EasyWithStrides')
        ? 'Easy running' : LABEL[result.purpose] : FALLBACK[stage.kind]
      const pace = stage.paceSecondsPerKm
      // Work shows its frozen target beside the observation, so the runner can see what the rep was aiming for.
      const guide = result?.purpose === 'Work' && validGuide(stage)
        ? ` · guide ${formatPaceRange(stage.fastestSecondsPerKm!, stage.slowestSecondsPerKm!, units)}${compared ? ' · estimated' : ''}` : ''
      const tone = !compared || coverageOf(stage) <= 0 ? 'is-plain' : result.observation === 'WithinGuide' ? 'is-good' : 'is-warn'
      return <li key={stage.number} className="workout-stage">
        <span className="workout-stage-mark" role="img" aria-label={coverageLabel(stage)} />
        <span className="workout-stage-name"><strong>{label}</strong>
          <span className="field-help">{planned(stage, units)}{guide}{coverageOf(stage) > 0 && coverageOf(stage) < .995 ? ` · ${Math.round(coverageOf(stage) * 100)}% of window recorded` : ''}</span>
        </span>
        <span className="workout-stage-pace mono">{pace != null && Number.isFinite(pace) && pace > 0 ? formatPace(pace, units) : '—'}</span>
        <span className={`workout-stage-verdict ${tone}`}>{coverageOf(stage) <= 0 ? 'Not enough data' : observation}</span>
      </li>
    })}</ol>
    <p className="field-help">Lined up from when you pressed start. These are estimated windows, not confirmed repetitions: a work comparison shows the pace in that window against its guide. Your check-in records what you did and how it felt.</p>
  </section>
}
