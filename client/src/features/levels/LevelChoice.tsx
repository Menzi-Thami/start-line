import { useId, useState } from 'react'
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
  levels?: LevelGuide['levels'] | null
  /** The answers have changed and the new figures are on their way. */
  working?: boolean
  /** What the figures cover, above the table. */
  about?: string
  /** The level the plan has now, when it's being changed. */
  current?: TrainingLevel | null
  error?: string
}

/** The notes about the level itself: too much for this runner, or more than the plan reaches. Others are about the plan as a whole, and wait until it's built. */
const LEVEL_NOTES = new Set(['hard-for-you', 'hard-for-new-runner', 'level-not-reached', 'long-run-time-limit', 'long-run-share', 'start-guessed', 'low-volume', 'break-cuts-build'])

const figures = (effort: PlanEffort, units: Units) =>
  `Longest run ${formatDistance(effort.longestRunKm, units)}, biggest week ${formatDistance(effort.biggestWeekKm, units)}, ${effort.hardDays > 0 ? `up to ${count(effort.hardDays, 'hard day')} a week` : 'no hard days'}.`

/** Easy, Medium or Hard, as three cards, with this runner's own distances at each when they're known. */
export function LevelChoice({ value, onChange, units, suggestion, levels, working = false, about, current, error }: Props) {
  const id = useId()
  // Once there's been a comparison it stays on the page, open or closed as the runner left it, while a new one is worked out.
  const [compared, setCompared] = useState(!!levels)
  if (levels && !compared) setCompared(true)
  const optionFor = (level: TrainingLevel) => levels?.find((l) => l.level === level)
  /** The API compares sizes. With as many hard days too, it's the same plan to the runner. */
  const sameness = (level: TrainingLevel) => {
    const option = optionFor(level)
    if (!option?.sameAs) return null
    return option.effort.hardDays === optionFor(option.sameAs)?.effort.hardDays ? `About the same as ${option.sameAs} for you.` : `About the same distances as ${option.sameAs} for you.`
  }
  const notes = (value && optionFor(value)?.warnings.filter((w) => LEVEL_NOTES.has(w.code))) || []
  return (
    <div className="level-choice">
      <fieldset className="field" aria-describedby={error ? `${id}-error` : undefined}>
        <legend className="field-label">How hard should your plan be?</legend>
        <div className="level-cards">
          {LEVELS.map(({ value: level, note }) => {
            const effort = optionFor(level)?.effort
            const same = sameness(level)
            const suggested = suggestion?.level === level
            return (
              <label className="choice level-card" key={level}>
                <input type="radio" name={`${id}-level`} value={level} checked={value === level} onChange={() => onChange(level)}
                  aria-labelledby={`${id}-${level}`} aria-describedby={`${id}-${level}-about`} />
                <span className="choice-name" id={`${id}-${level}`}>{level}</span>
                <span className="level-card-about" id={`${id}-${level}-about`}>
                  {current === level && <span className="tag">Your plan now</span>}
                  {suggested && <span className="tag level-suggested">Suggested for you</span>}
                  {effort ? <span className="level-figures">{figures(effort, units)}</span> : <span className="choice-meta">{note}</span>}
                  {same && <span className="level-reason">{same}</span>}
                  {suggested && suggestion.reason && <span className="level-reason">{inUnits(suggestion.reason, units)}</span>}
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
      {(levels || compared) && (
        <details className="disclosure level-compare">
          <summary>Compare how long your runs get</summary>
          {levels ? <Comparison levels={levels} value={value} units={units} about={about} />
            : <p className="field-help">{working ? 'Working it out…' : 'We can’t compare the three just now. You can still pick one.'}</p>}
        </details>
      )}
    </div>
  )
}

const WHOLE_PLAN = 'How far each kind of run gets in your plan, worked out from your race, goal, days and how much you run now.'

function Comparison({ levels, value, units, about = WHOLE_PLAN }: { levels: LevelGuide['levels']; value: TrainingLevel | null; units: Units; about?: string }) {
  const has = (key: 'tempoKm' | 'intervalsKm') => levels.some((l) => l.effort[key] != null)
  return (
    <>
      <p className="field-help">{about}</p>
      <EffortTable units={units} columns={levels.map((l) => ({ title: l.level, effort: l.effort, chosen: l.level === value }))} />
      {(has('tempoKm') || has('intervalsKm')) && (
        <p className="field-help">
          {has('tempoKm') && 'Tempo runs have a stretch that’s comfortably hard. '}
          {has('intervalsKm') && 'Intervals are short and fast, with easy running between. '}
          Distances include the warm-up and cool-down.
        </p>
      )}
      {levels.some((l) => l.effort.hardDays > 2) && <p className="field-help">A long run with faster running in it counts as a hard day.</p>}
    </>
  )
}
