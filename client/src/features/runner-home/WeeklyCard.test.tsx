import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { beforeEach, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { planFixture, server } from '../../test/server'
import type { CoachingProposal, GoalReview, TrainingPlan } from '../../lib/types'
import { goalChanges, mayOfferGoal } from './goal-prompt'
import { WeeklyCard } from './WeeklyCard'

const wednesday = '2026-11-04'
const monday = '2026-11-02'
const outlook = { verdict: 'AheadOfGoal', summary: 'You look fitter than 2:00:00 asks for.', reasons: [], suggestedGoal: '01:55:00', fitnessToday: null } as TrainingPlan['outlook']
const plan: TrainingPlan = { ...planFixture, race: { ...planFixture.race, date: '2027-01-10' }, goalTime: '02:00:00', outlook, replan: null, isPrivate: false }
const quicker: TrainingPlan = { ...plan, goalTime: '01:55:00', outlook: null, paces: plan.paces.map(p => ({ ...p, fastestSecondsPerKm: p.fastestSecondsPerKm - 10, slowestSecondsPerKm: p.slowestSecondsPerKm - 10 })) }
const review = { currentGoal: '02:00:00', suggestedGoal: '01:55:00', token: 'goal-token', current: plan, proposed: quicker } as GoalReview

const auth = { ...accountsOff, getToken: async () => 'token' }
const show = (props: Partial<Parameters<typeof WeeklyCard>[0]> = {}) => {
  const onGoalChanged = vi.fn()
  const actions = { review: vi.fn(), apply: vi.fn(), decline: vi.fn() }
  const view = render(<AuthContext.Provider value={auth}><WeeklyCard plan={plan} planId="plan-1" today={wednesday} units="km" actions={actions} onGoalChanged={onGoalChanged} {...props} /></AuthContext.Provider>)
  return { ...view, onGoalChanged, actions, user: userEvent.setup() }
}
const offer = (answer: GoalReview = review) => server.use(http.get('*/api/v1/me/plans/plan-1/goal/proposal', () => HttpResponse.json(answer)))

beforeEach(() => localStorage.clear())

it('shows what a faster goal changes before the runner takes it, then takes exactly that preview', async () => {
  const applied = vi.fn()
  offer()
  server.use(http.post('*/api/v1/me/plans/plan-1/goal/apply', async ({ request }) => { applied(await request.json()); return HttpResponse.json(review) }))
  const { user, onGoalChanged } = show()

  await user.click(await screen.findByRole('button', { name: 'Preview upgrade' }))
  expect(screen.getByText(/^Race pace: /)).toBeVisible()
  expect(screen.getByText(/completed runs, race date and running days stay/)).toBeVisible()
  expect(applied).not.toHaveBeenCalled()

  await user.click(screen.getByRole('button', { name: 'Train for 1:55:00' }))
  await vi.waitFor(() => expect(onGoalChanged).toHaveBeenCalledOnce())
  expect(applied).toHaveBeenCalledExactlyOnceWith({ token: 'goal-token' })
})

it('keeps a kept goal with the plan, so no other device asks again', async () => {
  const declined = vi.fn()
  offer()
  server.use(http.post('*/api/v1/me/plans/plan-1/goal/decline', async ({ request }) => { declined(await request.json()); return HttpResponse.json({ currentGoal: '02:00:00' }) }))
  const { user, onGoalChanged } = show()
  await user.click(await screen.findByRole('button', { name: 'Keep 2:00:00' }))
  await vi.waitFor(() => expect(screen.queryByRole('region', { name: 'Race goal review' })).toBeNull())
  expect(declined).toHaveBeenCalledExactlyOnceWith({ token: 'goal-token' })
  expect(onGoalChanged).not.toHaveBeenCalled()
  expect(localStorage.length).toBe(0)
})

it('keeps the card and says why when the goal could not be updated', async () => {
  offer()
  server.use(http.post('*/api/v1/me/plans/plan-1/goal/apply', () => HttpResponse.json({ status: 409, title: 'Review your goal again before updating it.' }, { status: 409 })))
  const { user, onGoalChanged } = show()
  await user.click(await screen.findByRole('button', { name: 'Preview upgrade' }))
  await user.click(screen.getByRole('button', { name: 'Train for 1:55:00' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Review your goal again')
  expect(onGoalChanged).not.toHaveBeenCalled()
})

it('asks about the week first on a Monday, and a declined week stays declined', async () => {
  offer()
  const week = {
    token: 'week-token', hasChanges: true, canApply: true,
    review: { reviewedWeek: '2026-10-26', targetWeek: monday, runsPlanned: 3, runsCompleted: 3, skipped: 0, missingCheckIns: 0, substitutions: 0, plannedKm: 30, reportedKm: 30, unknownDistances: 0, recovery: 'NotReported' },
    proposed: { plan, coaching: [{ weekStart: monday, verdict: 'Struggling', holdVolume: true, doseStep: -1, cutbackNow: false, reasons: ['MissedVolume'], fitness: null, paceFactor: 1 }] },
  } as unknown as CoachingProposal
  server.use(http.get('*/api/v1/me/plans/plan-1/coach/proposal', () => HttpResponse.json(week)))
  const first = show({ today: monday })
  await first.user.click(await screen.findByText('An easier week · Review week'))
  expect(screen.queryByRole('region', { name: 'Race goal review' })).toBeNull()
  await first.user.click(screen.getByRole('button', { name: 'Decline this change' }))
  expect(first.actions.decline).toHaveBeenCalledOnce()
  first.unmount()

  server.use(http.get('*/api/v1/me/plans/plan-1/coach/proposal', () => HttpResponse.json({ ...week, declined: true })))
  show({ today: monday })
  expect(await screen.findByRole('region', { name: 'Race goal review' })).toBeVisible()
  expect(screen.queryByText('An easier week · Review week')).toBeNull()
})

it('only asks the server when the plan suggests a goal it may offer', () => {
  expect(mayOfferGoal(plan, wednesday)).toBe(true)
  expect(mayOfferGoal({ ...plan, isPrivate: true }, wednesday)).toBe(false)
  expect(mayOfferGoal({ ...plan, outlook: null }, wednesday)).toBe(false)
  expect(mayOfferGoal({ ...plan, replan: { from: monday, setback: 'Illness', recentWeeklyKm: null } }, wednesday)).toBe(true)
  expect(mayOfferGoal({ ...plan, outlook: { ...outlook!, suggestedGoal: '02:06:00' }, replan: { from: monday, setback: 'Illness', recentWeeklyKm: null } }, wednesday)).toBe(false)
  expect(mayOfferGoal(plan, '2027-01-11')).toBe(false)
})

it('never claims more distance when the biggest week stays the same', () => {
  expect(goalChanges(plan, quicker, plan.weeks[0]!.startDate, 'km').at(-1)).toMatch(/^Biggest week stays at /)
})
