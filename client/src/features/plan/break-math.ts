import { addDays } from '../../lib/format'
import type { BreakActivity, BreakPreview, BreakReason, TrainingBreak, TrainingPlan } from '../../lib/types'

export const REASONS: readonly { value: BreakReason; label: string; headline: string }[] = [
  { value: 'Holiday', label: 'Holiday', headline: 'Enjoy your holiday 🌴' },
  { value: 'Work', label: 'Work', headline: 'Work first, running after' },
  { value: 'Travel', label: 'Travel', headline: 'Safe travels ✈️' },
  { value: 'Personal', label: 'Personal commitments', headline: 'Take the time you need' },
  { value: 'Illness', label: 'Illness', headline: 'Rest up and get well' },
  { value: 'Injury', label: 'Injury', headline: 'Give it time to heal' },
]

export const ACTIVITIES: readonly { value: BreakActivity; label: string; note: string }[] = [
  { value: 'Rest', label: 'Complete break', note: 'No running planned.' },
  { value: 'LightRunning', label: 'Light running', note: 'A few short, easy runs.' },
  { value: 'MaintainFitness', label: 'Maintain fitness', note: 'Less distance, with one harder run a week.' },
  { value: 'Flexible', label: 'Flexible training', note: 'Easy runs on the days you choose.' },
]

/** Said wherever a change drops the runner's own day-to-day changes, so it reads the same each time. */
export const CLEARS_CHANGES = 'Runs you moved or shortened from then on go back to how the plan wrote them.'

/** Time off to get better, which has its own slower way back. */
export const isRecovery = (reason: BreakReason) => reason === 'Illness' || reason === 'Injury'

export const daysBetween = (from: string, to: string) => Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000)

/** The break the runner is on today. */
export const breakToday = (plan: Pick<TrainingPlan, 'breaks'>, today: string): TrainingBreak | undefined =>
  plan.breaks?.find((b) => b.from <= today && today < b.back)

const WELCOME_DAYS = 7

/** A break that has just ended, until the runner says how they feel or a week has gone by. */
export function justBack(plan: Pick<TrainingPlan, 'breaks'>, today: string): TrainingBreak | undefined {
  if (breakToday(plan, today)) return undefined
  const last = (plan.breaks ?? []).filter((b) => b.back <= today).at(-1)
  return last && !last.welcomedBack && today < addDays(last.back, WELCOME_DAYS) ? last : undefined
}

/** What the way back looks like, in a sentence. */
export function wayBack(preview: Pick<BreakPreview, 'return' | 'rebuilt'>): string {
  switch (preview.return) {
    case 'Resume': return 'You pick your plan back up, starting with an easy run.'
    case 'EaseBack': return 'Your first days back are easy and a little shorter.'
    case 'ReducedWeek': return 'Your first week back is easy and shorter, then your plan builds again.'
    case 'RebuildEndurance': return 'Your distance builds back a little each week.'
    case 'Reassess': return preview.rebuilt ? 'The rest of your plan is built again from the day you return.' : 'You start small and your distance builds back a little each week.'
  }
}

const ORDER = ['Comfortable', 'Realistic', 'Ambitious', 'Aggressive', 'BigReach']

/** What the break does to the goal. It never promises more than the goal check does. */
export function goalNote({ before, after, days }: Pick<BreakPreview, 'before' | 'after' | 'days'>): string | null {
  const was = ORDER.indexOf(before.feasibility)
  const now = ORDER.indexOf(after.feasibility)
  if (now === ORDER.length - 1 && was < now) return 'Your goal becomes a big reach in the time that’s left. We’ll look at it again after your first week back.'
  if (now > was && was >= 0) return 'Your goal remains possible, but we’ll reassess after your first week back.'
  return days > 7 ? 'We’ll look at your goal again after your first week back.' : null
}
