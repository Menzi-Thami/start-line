import type { GoalFactor, GoalFeasibility } from '../../lib/types'

/** One word for how big an ask a goal is, the same wherever a goal is weighed up. */
export const FEASIBILITY: Record<GoalFeasibility, string> = {
  InsufficientEvidence: 'Not enough to go on',
  Comfortable: 'Comfortable',
  Realistic: 'Realistic',
  Ambitious: 'Ambitious',
  Aggressive: 'Aggressive',
  BigReach: 'Big reach',
}

const FACTORS: Record<GoalFactor['kind'], string> = {
  Speed: 'Speed',
  WeeklyDistance: 'Weekly distance',
  Endurance: 'Long-run endurance',
  RaceExperience: 'Race experience',
  PreparationTime: 'Time to prepare',
  Consistency: 'Consistency',
}

const LEVELS: Record<GoalFactor['level'], string> = { Strong: 'Strong', Good: 'Good', Developing: 'Building', NeedsWork: 'Needs work' }
const TIME_LEVELS: Record<GoalFactor['level'], string> = { Strong: 'Plenty', Good: 'Plenty', Developing: 'Enough', NeedsWork: 'Short' }

export const factorWords = ({ kind, level }: GoalFactor): [string, string] => [FACTORS[kind], (kind === 'PreparationTime' ? TIME_LEVELS : LEVELS)[level]]
