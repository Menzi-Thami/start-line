import { expect, it } from 'vitest'
import { planFixture } from '../../test/server'
import type { TrainingPlan } from '../../lib/types'
import { goalPrompt } from './goal-prompt'

const today = '2026-11-02'
const plan: TrainingPlan = {
  ...planFixture,
  race: { ...planFixture.race, date: '2027-01-10' },
  weeks: [{ ...planFixture.weeks[0]!, startDate: today, phase: 'Build', isCutback: false }],
  goalTime: '02:00:00',
  suggestedGoal: '01:55:00',
  outlook: null,
  replan: null,
  isPrivate: false,
}

it('offers both directions without changing the race target', () => {
  expect(goalPrompt(plan, today)?.faster).toBe(true)
  expect(goalPrompt({ ...plan, suggestedGoal: '02:05:00' }, today)?.faster).toBe(false)
  expect(plan.goalTime).toBe('02:00:00')
})

it('keeps upgrades out of private, cutback, taper and completed plans', () => {
  expect(goalPrompt({ ...plan, isPrivate: true }, today)).toBeNull()
  expect(goalPrompt({ ...plan, weeks: [{ ...plan.weeks[0]!, isCutback: true }] }, today)).toBeNull()
  expect(goalPrompt({ ...plan, weeks: [{ ...plan.weeks[0]!, phase: 'Taper' }] }, today)).toBeNull()
  expect(goalPrompt(plan, '2027-01-11')).toBeNull()
})
