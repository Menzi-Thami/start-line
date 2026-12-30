import { formatDistance, type Units } from '../../lib/format'
import type { GeneratePlanRequest, TrainingLevel } from '../../lib/types'

export const LEVELS: readonly { value: TrainingLevel; note: string }[] = [
  { value: 'Easy', note: 'Shorter runs and no more than one hard day a week.' },
  { value: 'Medium', note: 'Steady building and up to two hard days a week.' },
  { value: 'Hard', note: 'Longer runs and up to three hard days a week, for runners who already train a lot.' },
]

/** "Medium plan", or "Hard plan, medium workouts" when the workouts differ. */
export const planWords = (level: TrainingLevel, workouts?: TrainingLevel | null) =>
  `${level} plan${workouts && workouts !== level ? `, ${workouts.toLowerCase()} workouts` : ''}`

/** Workouts as the API takes them: only when they differ from the plan. */
export const workoutsFor = (level: TrainingLevel, workouts: TrainingLevel | null | undefined): TrainingLevel | null =>
  workouts && workouts !== level ? workouts : null

/** These answers at the difficulty the saved plan has, with where an earlier change of it took over. */
export function withLevelOf(request: GeneratePlanRequest, saved: GeneratePlanRequest): GeneratePlanRequest {
  return {
    ...request, version: saved.version, level: saved.level, workouts: saved.workouts,
    levelFrom: saved.levelFrom, levelFromKm: saved.levelFromKm, levelFromLongKm: saved.levelFromLongKm,
  }
}

/** A distance without its unit, for a table that says the unit once. */
export const bareDistance = (km: number, units: Units) => formatDistance(km, units).replace(` ${units}`, '')
