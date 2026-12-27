import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import type { BreakPreview, BreakRequest, TrainingBreak, TrainingPlan } from '../../lib/types'
import { planFixture } from '../../test/server'
import { ChangePlan } from './ChangePlan'
import { breakToday, goalNote, justBack } from './break-math'

const today = '2026-10-22'
const figures = { goal: '00:25:00', feasibility: 'Realistic', raceDate: planFixture.race.date, returnWeekKm: 24, firstLongRunKm: 10, firstLongRunOn: '2026-11-08' } as const
const previewOf = (rest: BreakRequest, over: Partial<BreakPreview> = {}): BreakPreview => ({
  token: 'T'.repeat(64), from: rest.from, back: rest.back, days: 10, daysToRace: 21, return: 'ReducedWeek', rebuilt: false, canMoveRace: false, clearsChanges: false,
  suggestedGoal: null, before: figures, after: { ...figures, feasibility: 'Ambitious', returnWeekKm: 15.5, firstLongRunKm: 6.5 }, ...over,
})
const restOf = (over: Partial<TrainingBreak> = {}): TrainingBreak =>
  ({ id: 'break-1', from: '2026-10-26', back: '2026-11-02', reason: 'Holiday', activity: 'Rest', days: null, return: 'EaseBack', welcomedBack: null, enteredOn: null, ...over })

function setup(plan: TrainingPlan = planFixture, over: Partial<BreakPreview> = {}) {
  const breaks = {
    preview: vi.fn(async (rest: BreakRequest) => previewOf(rest, over)),
    save: vi.fn().mockResolvedValue(undefined), cancel: vi.fn().mockResolvedValue(undefined), welcomeBack: vi.fn().mockResolvedValue(undefined),
  }
  const life = { preview: vi.fn(), apply: vi.fn(), restore: vi.fn() }
  render(<ChangePlan plan={plan} today={today} units="km" life={life} breaks={breaks} />)
  return breaks
}

const open = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(screen.getByText('Change my plan', { selector: 'summary' }))
  await user.click(screen.getByRole('button', { name: 'Plan a break' }))
}
const dates = async (user: ReturnType<typeof userEvent.setup>, from: string, back: string) => {
  await user.clear(screen.getByLabelText('First day away'))
  await user.type(screen.getByLabelText('First day away'), from)
  await user.type(screen.getByLabelText('Back to training on'), back)
}

describe('Plan a break', () => {
  it('shows what the break changes before anything is saved, then saves exactly that', async () => {
    const breaks = setup()
    const user = userEvent.setup()
    await open(user)
    await dates(user, '2026-10-26', '2026-11-05')
    await user.click(screen.getByRole('radio', { name: /Light running/ }))
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))

    expect(await screen.findByRole('heading', { name: 'Enjoy your holiday 🌴' })).toBeVisible()
    const table = within(screen.getByRole('table'))
    expect(table.getByRole('row', { name: 'Goal difficulty Realistic Ambitious' })).toBeVisible()
    expect(table.getByRole('row', { name: 'Return week 24 km 15.5 km' })).toBeVisible()
    expect(table.getByRole('row', { name: 'First long run back 10 km 6.5 km' })).toBeVisible()
    expect(screen.getByText('Your goal remains possible, but we’ll reassess after your first week back.')).toBeVisible()
    expect(breaks.save).not.toHaveBeenCalled()

    await user.click(screen.getByRole('button', { name: 'Confirm break' }))
    const asked = { from: '2026-10-26', back: '2026-11-05', reason: 'Holiday', activity: 'LightRunning', days: null, moveRace: false, id: null }
    expect(breaks.save).toHaveBeenCalledExactlyOnceWith(asked, 'T'.repeat(64))
    expect(await screen.findByRole('status')).toHaveTextContent('Your break is saved.')
  })

  it('can be told about a break that already began, or is already over', async () => {
    const breaks = setup(planFixture, { days: 3 })
    const user = userEvent.setup()
    await open(user)
    expect(screen.getByText(/Pick the day it began, even if you’re back already/)).toBeVisible()
    expect(screen.getByLabelText('First day away')).toHaveAttribute('min', planFixture.startDate)
    await dates(user, '2026-10-19', today)
    // It's over, so there's no running left to choose.
    expect(screen.queryByRole('radio')).toBeNull()
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    expect(await screen.findByRole('heading', { name: 'Good to have you back' })).toBeVisible()
    expect(screen.getByText(/Runs you logged since .* stay/)).toBeVisible()
    expect(screen.getByRole('row', { name: /^Next seven days/ })).toBeVisible()
    expect(breaks.preview).toHaveBeenCalledWith(expect.objectContaining({ from: '2026-10-19', back: today, activity: 'Rest' }))
  })

  it('rests completely for illness and injury, and says when to get help', async () => {
    const breaks = setup()
    const user = userEvent.setup()
    await open(user)
    await dates(user, today, '2026-10-29')
    await user.click(screen.getByRole('radio', { name: /Maintain fitness/ }))
    await user.selectOptions(screen.getByLabelText('Reason'), 'Injury')
    expect(screen.queryByRole('radio')).toBeNull()
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    expect(await screen.findByText(/see a doctor or physio/)).toBeVisible()
    expect(breaks.preview).toHaveBeenCalledWith(expect.objectContaining({ reason: 'Injury', activity: 'Rest' }))
  })

  it('needs at least one day for flexible training, and offers to move only a race that can move', async () => {
    const breaks = setup(planFixture, { canMoveRace: true })
    const user = userEvent.setup()
    await open(user)
    await dates(user, '2026-10-26', '2026-11-05')
    await user.click(screen.getByRole('radio', { name: /Flexible training/ }))
    expect(screen.getByRole('button', { name: 'Show what changes' })).toBeDisabled()
    await user.click(screen.getByRole('checkbox', { name: 'Wednesday' }))
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    await user.click(await screen.findByRole('checkbox', { name: /My race date can move/ }))
    expect(breaks.preview).toHaveBeenLastCalledWith(expect.objectContaining({ days: ['Wednesday'], moveRace: true }))
  })

  it('keeps the answers and says why when a break can’t be planned', async () => {
    const breaks = setup()
    breaks.preview.mockRejectedValueOnce(new Error('This overlaps another break. Change that one instead.'))
    const user = userEvent.setup()
    await open(user)
    await dates(user, '2026-10-26', '2026-11-05')
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('This overlaps another break.')
    expect(screen.getByLabelText('Back to training on')).toHaveValue('2026-11-05')
  })

  it('lists breaks ahead to change or cancel, and one entered late to take back', async () => {
    const breaks = setup({ ...planFixture, breaks: [restOf({ id: 'late', from: '2026-10-12', back: '2026-10-20', enteredOn: '2026-10-21', welcomedBack: '2026-10-21' }), restOf()] })
    const user = userEvent.setup()
    await user.click(screen.getByText('Change my plan', { selector: 'summary' }))
    expect(screen.getAllByRole('button', { name: /^Change the break/ })).toHaveLength(1)
    await user.click(screen.getAllByRole('button', { name: /^Cancel the break/ })[0]!)
    expect(breaks.cancel).toHaveBeenCalledExactlyOnceWith('late')
  })
})

describe('break days', () => {
  it('is on a break until the day training resumes, then welcomes the runner for a week or until they answer', () => {
    const plan = { breaks: [restOf()] }
    expect(breakToday(plan, '2026-10-25')).toBeUndefined()
    expect(breakToday(plan, '2026-11-01')?.id).toBe('break-1')
    expect(breakToday(plan, '2026-11-02')).toBeUndefined()
    expect(justBack(plan, '2026-11-02')?.id).toBe('break-1')
    expect(justBack(plan, '2026-11-09')).toBeUndefined()
    expect(justBack({ breaks: [restOf({ welcomedBack: '2026-11-02' })] }, '2026-11-03')).toBeUndefined()
  })

  it('never promises a goal the goal check has given up on', () => {
    const after = (feasibility: BreakPreview['after']['feasibility']) => goalNote({ before: figures, after: { ...figures, feasibility }, days: 5 })
    expect(after('Realistic')).toBeNull()
    expect(after('Ambitious')).toMatch(/remains possible/)
    expect(after('BigReach')).toMatch(/big reach/)
  })
})
