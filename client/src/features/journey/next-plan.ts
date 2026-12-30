import { addDays, parseTimeSpan } from '../../lib/format'
import type { RecentResultInputs } from '../../lib/plan-url'
import type { DayOfWeek, Experience, NextGoal, NextGoals, TrainingLevel } from '../../lib/types'

/** A new plan's answers, filled in from the last one. The runner still goes through them, and picks the race. */
export interface PlanPreset {
  distanceKm: number
  goalSeconds: number
  raceDate: string
  startOn: string
  weeks: number
  runDays: DayOfWeek[]
  longRunDay: DayOfWeek
  strengthDays: DayOfWeek[]
  experience: Experience
  currentWeeklyKm?: number
  /** How hard the last plan was, already picked for the next one. Where it changed over part-way never carries. */
  level?: TrainingLevel
  workouts?: TrainingLevel
  recent?: RecentResultInputs
}

/** How long a plan usually is for a distance, as the API has it for the race just run. */
const weeksFor = (km: number) => (km <= 6 ? 8 : km <= 12 ? 10 : km <= 25 ? 12 : 16)

/** A result older than this no longer says how fast a runner is today. */
const RESULT_DAYS = 42

export function presetFor(goal: NextGoal, from: NextGoals, today: string): PlanPreset {
  const { defaults, goals } = from
  const weeks = goal.distanceKm === goals!.recommended.distanceKm ? goals!.weeks : weeksFor(goal.distanceKm)
  const finish = from.finishTime ? parseTimeSpan(from.finishTime) : null
  return {
    distanceKm: goal.distanceKm,
    goalSeconds: parseTimeSpan(goal.goal) ?? 0,
    startOn: goals!.startOn,
    // The Sunday the last week ends on: a date to aim for until they pick a race.
    raceDate: addDays(goals!.startOn, weeks * 7 - 1),
    weeks,
    runDays: defaults?.runDays ?? ['Tuesday', 'Thursday', 'Saturday', 'Sunday'],
    longRunDay: defaults?.longRunDay ?? 'Sunday',
    strengthDays: defaults?.strengthDays ?? [],
    experience: defaults?.experience ?? 'Regular',
    currentWeeklyKm: defaults?.currentWeeklyKm ?? undefined,
    level: defaults?.level ?? undefined,
    workouts: defaults?.workouts ?? undefined,
    recent: finish && from.distanceKm && from.raceDate && from.raceDate >= addDays(today, -RESULT_DAYS)
      ? { km: from.distanceKm, seconds: finish, date: from.raceDate } : undefined,
  }
}
