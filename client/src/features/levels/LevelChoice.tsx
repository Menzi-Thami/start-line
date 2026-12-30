import { useId } from 'react'
import { formatDistance, inUnits, type Units } from '../../lib/format'
import { count } from '../../lib/plural'
import type { LevelGuide, PlanEffort, TrainingLevel } from '../../lib/types'
import { FieldError } from '../builder/controls'
import { EffortTable } from './EffortTable'
import { LEVELS } from './level-words'
import './levels.css'

interface Props {
  /** The runner's pick. Null until they make one, for a plan built before levels. */
  value: TrainingLevel | null
  onChange: (level: TrainingLevel) => void
  units: Units
  /** What suits this runner, and why. It's only ever a label: the runner taps the one they want. */
  suggestion?: { level: TrainingLevel; reason: string | null } | null
  /** This runner's own plan at each level, when it's known. */
  levels?: LevelGuide['levels']
  /** The level the plan has now, when it's being changed. */
  current?: TrainingLevel | null
  error?: string
}

/** The notes that say why a plan falls short of its level. Others are about the plan as a whole, and wait until it's built. */
const LEVEL_NOTES = new Set(['level-not-reached', 'long-run-time-limit', 'long-run-share', 'start-guessed', 'low-volume'])

const figures = (effort: PlanEffort, units: Units) =>
  `Longest run ${formatDistance(effort.longestRunKm, units)}, biggest week ${formatDistance(effort.biggestWeekKm, units)}, up to ${count(effort.hardDays, 'hard day')} a week.`

/** Easy, Medium or Hard, as three cards, with this runner's own distances at each when they're known. */
export function LevelChoice({ value, onChange, units, suggestion, levels, current, error }: Props) {
  const id = useId()
  const optionFor = (level: TrainingLevel) => levels?.find((l) => l.level === level)
  const notes = (value && optionFor(value)?.warnings.filter((w) => LEVEL_NOTES.has(w.code))) || []
  return (
    <div className="level-choice">
      <fieldset className="field" aria-describedby={error ? `${id}-error` : undefined}>
        <legend className="field-label">How hard should your plan be?</legend>
        <div className="level-cards">
          {LEVELS.map(({ value: level, note }) => {
            const effort = optionFor(level)?.effort
            const suggested = suggestion?.level === level
            return (
              <label className="choice level-card" key={level}>
                <input type="radio" name={`${id}-level`} value={level} checked={value === level} onChange={() => onChange(level)}
                  aria-labelledby={`${id}-${level}`} aria-describedby={`${id}-${level}-about`} />
                <span className="choice-name" id={`${id}-${level}`}>{level}</span>
                <span className="level-card-about" id={`${id}-${level}-about`}>
                  {current === level && <span className="tag">Your plan now</span>}
                  {suggested && <span className="tag level-suggested">Suggested for you</span>}
                  <span className="choice-meta">{note}</span>
                  {suggested && suggestion.reason && <span className="level-reason">{inUnits(suggestion.reason, units)}</span>}
                  {effort && <span className="level-figures">{figures(effort, units)}</span>}
                </span>
              </label>
            )
          })}
        </div>
        <FieldError id={`${id}-error`} message={error} />
      </fieldset>
      <div aria-live="polite">
        {notes.map((w) => <p className="field-help" key={w.code}>{inUnits(w.message, units)}</p>)}
      </div>
      {levels && <CompareLevels levels={levels} value={value} units={units} />}
    </div>
  )
}

function CompareLevels({ levels, value, units }: { levels: LevelGuide['levels']; value: TrainingLevel | null; units: Units }) {
  const has = (key: 'tempoKm' | 'intervalsKm') => levels.some((l) => l.effort[key] != null)
  return (
    <details className="disclosure level-compare">
      <summary>Compare the three</summary>
      <p className="field-help">How far each kind of run gets in your plan, worked out from your race, goal, days and how much you run now.</p>
      <EffortTable units={units} columns={levels.map((l) => ({ title: l.level, effort: l.effort, chosen: l.level === value }))} />
      {(has('tempoKm') || has('intervalsKm')) && (
        <p className="field-help">
          {has('tempoKm') && 'Tempo runs have a stretch that’s comfortably hard. '}
          {has('intervalsKm') && 'Intervals are short and fast, with easy running between. '}
          Distances include the warm-up and cool-down.
        </p>
      )}
    </details>
  )
}
