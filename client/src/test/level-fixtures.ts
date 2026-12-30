import type { LevelGuide, LevelPreview, PlanEffort, PlanLevel } from '../lib/types'
import plan from './fixtures/plan-5k.json'
import type { TrainingPlan } from '../lib/types'

const effort = (over: Partial<PlanEffort>): PlanEffort => ({ biggestWeekKm: 48, longestRunKm: 26, hardDays: 1, everydayKm: 8, recoveryKm: 6, tempoKm: 9, intervalsKm: 8, ...over })

export const easyEffort = effort({})
export const mediumEffort = effort({ biggestWeekKm: 63.5, longestRunKm: 31, hardDays: 2, everydayKm: 11, recoveryKm: 8, tempoKm: 12, intervalsKm: 11 })
export const hardEffort = effort({ biggestWeekKm: 78, longestRunKm: 34, hardDays: 2, everydayKm: 14, recoveryKm: 10, tempoKm: 16, intervalsKm: 13.5 })

/** An invented marathon runner's plan at each level, with one suggested. */
export const levelGuide: LevelGuide = {
  suggested: 'Hard',
  reason: 'You already run about 60 km a week, so you have the base for it.',
  levels: [
    { level: 'Easy', effort: easyEffort, warnings: [], sameAs: null },
    { level: 'Medium', effort: mediumEffort, warnings: [], sameAs: null },
    { level: 'Hard', effort: hardEffort, sameAs: null, warnings: [
      { code: 'long-run-time-limit', message: 'At your pace, long runs stop at 3 h 30 min, which is about 34 km. Longer than that takes more out of you than it gives back.' },
      { code: 'starts-later', message: 'Your plan starts next Monday.' },
    ] },
  ],
}

/** Too little time to build: Medium and Hard come out the same, and nothing is hard enough to count. */
export const levelGuideAlike: LevelGuide = {
  suggested: null,
  reason: null,
  levels: [
    { level: 'Easy', effort: effort({ biggestWeekKm: 24, longestRunKm: 12, hardDays: 0 }), warnings: [], sameAs: null },
    { level: 'Medium', effort: effort({ biggestWeekKm: 30, longestRunKm: 14, hardDays: 2 }), warnings: [], sameAs: null },
    { level: 'Hard', effort: effort({ biggestWeekKm: 30.5, longestRunKm: 14, hardDays: 2 }), warnings: [], sameAs: 'Medium' },
  ],
}

/** Until a test says otherwise: three plans, and nothing to suggest one by. */
export const levelGuideUnknown: LevelGuide = { ...levelGuide, suggested: null, reason: null }

export const mediumPlan: PlanLevel = { level: 'Medium', workouts: null, canChange: true, whyNot: null, suggested: null, reason: null, levels: levelGuide.levels }

const weeks = (plan as TrainingPlan).weeks

/** The 5K fixture plan made easier from its third week. */
export const easierPreview: LevelPreview = {
  token: 'L'.repeat(64),
  from: weeks[2]!.startDate,
  level: 'Easy',
  workouts: null,
  before: mediumEffort,
  after: easyEffort,
  weeks: weeks.slice(2).map((week) => ({ ...week, plannedKm: Math.max(5, week.plannedKm - 5) })),
  warnings: [],
}
