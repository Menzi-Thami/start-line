import { formatDistance, type Units } from '../../lib/format'
import type { TrainingLevel } from '../../lib/types'

export const LEVELS: readonly { value: TrainingLevel; note: string }[] = [
  { value: 'Easy', note: 'Shorter runs and one hard session a week.' },
  { value: 'Medium', note: 'Steady building and up to two hard sessions a week.' },
  { value: 'Hard', note: 'Longer runs and two hard sessions a week, for runners who already train a lot.' },
]

/** "Medium plan", or "Hard plan, medium workouts" when the workouts differ. */
export const planWords = (level: TrainingLevel, workouts?: TrainingLevel | null) =>
  `${level} plan${workouts && workouts !== level ? `, ${workouts.toLowerCase()} workouts` : ''}`

/** Workouts as the API takes them: only when they differ from the plan. */
export const workoutsFor = (level: TrainingLevel, workouts: TrainingLevel | null | undefined): TrainingLevel | null =>
  workouts && workouts !== level ? workouts : null

/** A distance without its unit, for a table that says the unit once. */
export const bareDistance = (km: number, units: Units) => formatDistance(km, units).replace(` ${units}`, '')
