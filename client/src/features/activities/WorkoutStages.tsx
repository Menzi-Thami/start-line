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

/** Plot the measured pace and frozen range. Status comes from the API's assessment. */
function paceWindow(stage: Stage) {
  if (!validGuide(stage) || stage.paceSecondsPerKm == null || !Number.isFinite(stage.paceSecondsPerKm) || stage.paceSecondsPerKm <= 0) return null
  const fast = stage.fastestSecondsPerKm!, slow = stage.slowestSecondsPerKm!, actual = stage.paceSecondsPerKm
  const padding = Math.max((slow - fast) * .8, (fast + (slow - fast) / 2) * .06, 10)
  const lower = Math.max(0, Math.min(fast - padding, actual - padding * .35))
  const upper = Math.max(slow + padding, actual + padding * .35)
  if (!Number.isFinite(upper - lower) || upper <= lower) return null
  const position = (pace: number) => (upper - pace) / (upper - lower) * 100
  return { band: position(slow), width: position(fast) - position(slow), dot: position(actual) }
}

function workObservation(result: StageAssessment, stage: Stage) {
  if (result.observation === 'WithinGuide')
    return stage.paceSecondsPerKm! < stage.fastestSecondsPerKm! || stage.paceSecondsPerKm! > stage.slowestSecondsPerKm!
      ? 'Near pace' : 'On pace'
  if (result.observation === 'FasterThanGuide') return 'Faster than planned'
  if (result.observation === 'SlowerThanGuide') return 'Slower than planned'
  return OBSERVATION[result.observation]
}

/** Observed values in estimated windows. Assessment policy comes from the shared session-specific API model. */
export function WorkoutStages({ execution, assessment, units, trial = false }: {
  execution?: WorkoutExecution | null
  assessment?: SessionAssessment | null
  units: Units
  /** A planned time trial is timed over its quickest stretch, not from where the plan would put it. */
  trial?: boolean
}) {
  if (!execution?.stages.length) {
    return <section className="panel"><h3>Each part of the workout</h3><p>This run can’t be split into the workout’s parts: the recording doesn’t have the detail.</p></section>
  }
  const workNumbers = new Map(assessment?.stages.filter(part => part.purpose === 'Work').map((part, index) => [part.number, index + 1]))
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
      const work = stage.kind === 'Run' && result?.purpose === 'Work'
      // Old/missing assessments and supporting parts never inherit the retired generic pace grade.
      const compared = !support && result != null && result.confidence !== 'Unknown' && COMPARED.has(result.observation)
      const plot = work && compared && coverageOf(stage) > 0 ? paceWindow(stage) : null
      const observation = plot ? workObservation(result!, stage) : support
        ? result?.purpose === 'Stride' ? 'Relaxed effort' : stage.kind === 'Recover' ? 'Walk or jog' : 'Easy effort'
        : work && compared ? 'Not enough data' : compared ? OBSERVATION[result.observation] : result?.limit ? LIMIT[result.limit] : 'Not pace-assessed'
      const label = result ? result.purpose === 'Main' && (assessment?.purpose === 'Easy' || assessment?.purpose === 'EasyWithStrides')
        ? 'Easy running' : LABEL[result.purpose] : FALLBACK[stage.kind]
      const pace = stage.paceSecondsPerKm
      const guide = result?.purpose === 'Work' && validGuide(stage)
        ? formatPaceRange(stage.fastestSecondsPerKm!, stage.slowestSecondsPerKm!, units) : null
      const tone = !compared || work && !plot || coverageOf(stage) <= 0 ? 'is-plain' : result.observation === 'WithinGuide' ? 'is-good' : 'is-warn'
      return <li key={stage.number} className={`workout-stage ${work ? 'is-work' : support ? 'is-support' : 'is-main'}`}>
        <span className="workout-stage-mark" role="img" aria-label={coverageLabel(stage)} />
        <span className="workout-stage-name"><strong>{work ? `${label} ${workNumbers.get(stage.number)}` : label}</strong>
          <span className="field-help">{planned(stage, units)}{coverageOf(stage) > 0 && coverageOf(stage) < .995 ? ` · ${Math.round(coverageOf(stage) * 100)}% of window recorded` : ''}</span>
        </span>
        <span className="workout-stage-pace mono">{pace != null && Number.isFinite(pace) && pace > 0 ? formatPace(pace, units) : '—'}</span>
        {guide && <span className="workout-stage-guide">Planned <span className="mono">{guide}</span></span>}
        <span className={`workout-stage-verdict ${tone}`}>
          {plot && <span aria-hidden="true">{result!.observation === 'WithinGuide' ? '✓ ' : result!.observation === 'FasterThanGuide' ? '→ ' : '← '}</span>}
          <span className="workout-stage-status">{coverageOf(stage) <= 0 ? 'Not enough data' : observation}</span>
        </span>
        {plot && <div className={`workout-pace-window ${tone}`} role="img"
          aria-label={`${result!.confidence === 'Recorded' ? 'Recorded' : 'Estimated'} window pace ${formatPace(pace!, units)}; planned ${guide}; ${observation.toLowerCase()}`}>
          <span className="workout-pace-track"><span className="workout-pace-band" style={{ left: `${plot.band}%`, width: `${plot.width}%` }} />
            <span className="workout-pace-dot" style={{ left: `${plot.dot}%` }} /></span>
          <span className="workout-pace-direction"><span>Slower</span><span>Faster →</span></span>
        </div>}
      </li>
    })}</ol>
    <details className="workout-window-help"><summary>About these pace windows</summary>
      <p className="field-help">{trial ? 'Your time trial is timed over its quickest stretch, wherever you ran it. The other parts are lined up' : 'Lined up'} from when you pressed start. These are estimated windows, not confirmed repetitions: a work comparison shows the pace in that window against its guide. Near pace means the observation is just outside the planned range but within its assessment tolerance.</p>
    </details>
  </section>
}
