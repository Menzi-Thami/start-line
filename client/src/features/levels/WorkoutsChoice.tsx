import { useId } from 'react'
import type { TrainingLevel } from '../../lib/types'
import { FieldError } from '../builder/controls'
import { LEVELS } from './level-words'

interface Props {
  /** Null: the same as the plan. */
  value: TrainingLevel | null
  onChange: (workouts: TrainingLevel | null) => void
  error?: string
}

/** For the few who want a different level for their hard sessions than for their distances. */
export function WorkoutsChoice({ value, onChange, error }: Props) {
  const id = useId()
  return (
    <fieldset className="field level-workouts" aria-describedby={`${id}-help${error ? ` ${id}-error` : ''}`}>
      <legend className="field-label">Workout difficulty</legend>
      <p className="field-help" id={`${id}-help`}>For example, long distances with gentler workouts.</p>
      <div className="pills">
        {[null, ...LEVELS.map((l) => l.value)].map((option) => (
          <label className="pill" key={option ?? 'same'}>
            <input type="radio" name={`${id}-workouts`} checked={value === option} onChange={() => onChange(option)} />
            {option ?? 'Same as my plan'}
          </label>
        ))}
      </div>
      <FieldError id={`${id}-error`} message={error} />
    </fieldset>
  )
}
