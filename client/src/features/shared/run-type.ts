import type { SessionType } from '../../lib/types'

export type RunFamily = 'recovery' | 'easy' | 'long' | 'tempo' | 'speed' | 'race' | 'gym'

/** What each session is, in a word or two, and the colour family it belongs to. */
const TYPES: Record<SessionType, { family: RunFamily; label: string }> = {
  Recovery: { family: 'recovery', label: 'Recovery' },
  Shakeout: { family: 'recovery', label: 'Shakeout' },
  Easy: { family: 'easy', label: 'Easy' },
  EasyWithStrides: { family: 'easy', label: 'Easy + strides' },
  MediumLongRun: { family: 'long', label: 'Medium-long' },
  LongRun: { family: 'long', label: 'Easy long run' },
  LongRunFastFinish: { family: 'long', label: 'Long run, fast finish' },
  LongRunRacePace: { family: 'long', label: 'Long run + race pace' },
  Tempo: { family: 'tempo', label: 'Tempo' },
  CruiseIntervals: { family: 'tempo', label: 'Threshold' },
  ProgressionRun: { family: 'tempo', label: 'Progression' },
  Intervals: { family: 'speed', label: 'Intervals' },
  Hills: { family: 'speed', label: 'Hills' },
  Fartlek: { family: 'speed', label: 'Fartlek' },
  RacePace: { family: 'race', label: 'Race pace' },
  Race: { family: 'race', label: 'Race day' },
  Strength: { family: 'gym', label: 'Gym' },
}

const FOUR_BY_FOUR = /\b4\s*[x×]\s*4\b(?!\s*(?:k|m\b|00))/i
export const TIME_TRIAL = /\btime trial\b/i

/** Plans name a Norwegian 4x4 or a time trial in the title only: both are too different from their type to share its label. */
export function runType({ type, title }: { type: SessionType; title?: string | null }) {
  const known = TYPES[type]
  if (type === 'Intervals' && title && FOUR_BY_FOUR.test(title)) return { ...known, label: 'Norwegian 4x4' }
  if (type !== 'Race' && type !== 'Strength' && title && TIME_TRIAL.test(title)) return { family: 'race' as const, label: 'Time trial' }
  return known
}
