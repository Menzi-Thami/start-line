import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { ApiError } from '../../lib/api-client'
import type { PlanLevel } from '../../lib/types'
import { easierPreview, mediumPlan } from '../../test/level-fixtures'
import { planFixture } from '../../test/server'
import { ChangePlan } from '../plan/ChangePlan'

async function open(now: PlanLevel = mediumPlan, plan = planFixture) {
  const levels = {
    get: vi.fn().mockResolvedValue(now),
    preview: vi.fn().mockResolvedValue(easierPreview),
    apply: vi.fn().mockResolvedValue(undefined),
  }
  const user = userEvent.setup()
  render(<ChangePlan plan={plan} today="2026-10-22" units="km" levels={levels} onReplan={vi.fn()} />)
  await user.click(screen.getByText('Change my plan', { selector: 'summary' }))
  await user.click(screen.getByRole('button', { name: 'Make it easier or harder' }))
  return { levels, user }
}
const pick = async (user: ReturnType<typeof userEvent.setup>, level: string) => {
  const cards = within(await screen.findByRole('group', { name: 'How hard should your plan be?' }))
  await user.click(cards.getByRole('radio', { name: level }))
  await user.click(screen.getByRole('button', { name: 'Show what changes' }))
}

describe('Change my plan: easier or harder', () => {
  it('shows the new weeks first, and saves only what was shown', async () => {
    const { levels, user } = await open({ ...mediumPlan, suggested: 'Hard', reason: 'You already run about 60 km a week, so you have the base for it.' })
    const cards = within(await screen.findByRole('group', { name: 'How hard should your plan be?' }))
    expect(cards.getByRole('radio', { name: 'Medium' })).toBeChecked()
    expect(cards.getByRole('radio', { name: 'Medium' })).toHaveAccessibleDescription(/Your plan now/)
    expect(cards.getByRole('radio', { name: 'Hard' })).toHaveAccessibleDescription(/Suggested for you/)
    expect(screen.getByText('Workout difficulty', { selector: 'summary' }).closest('details')).not.toHaveAttribute('open')
    // The plan they have is nothing to look at.
    expect(screen.getByRole('button', { name: 'Show what changes' })).toBeDisabled()

    await pick(user, 'Easy')
    expect(levels.preview).toHaveBeenCalledExactlyOnceWith({ level: 'Easy', workouts: null })
    expect(await screen.findByRole('heading', { name: 'Easy plan' })).toHaveFocus()
    expect(screen.queryByText(/Runs you moved or shortened/)).toBeNull()
    expect(screen.getByText(/^Starts Monday 26 October 2026\. Weeks you’ve already done stay as they are\.$/)).toBeVisible()
    const table = within(screen.getByRole('table'))
    expect(table.getByRole('row', { name: 'Longest run 31 26' })).toBeVisible()
    expect(table.getByRole('row', { name: 'Biggest week 63.5 48' })).toBeVisible()
    expect(table.getByRole('row', { name: 'Hard days a week 2 1' })).toBeVisible()
    const week = planFixture.weeks[2]!
    expect(screen.getByText(`Week ${week.number} · ${week.plannedKm} km → ${easierPreview.weeks[0]!.plannedKm} km`)).toBeVisible()
    expect(levels.apply).not.toHaveBeenCalled()

    await user.click(screen.getByRole('button', { name: 'Use this plan' }))
    expect(levels.apply).toHaveBeenCalledExactlyOnceWith({ level: 'Easy', workouts: null }, easierPreview.token)
    expect(await screen.findByText('Your plan has changed: easy plan from Mon 26 Oct.')).toBeVisible()
    expect(screen.getByRole('button', { name: 'Make it easier or harder' })).toHaveFocus()
    expect(screen.queryByRole('button', { name: 'Use this plan' })).toBeNull()
  })

  it('leaves everything alone when they keep their plan', async () => {
    const { levels, user } = await open()
    await pick(user, 'Easy')
    await user.click(await screen.findByRole('button', { name: 'Keep my plan' }))
    expect(levels.apply).not.toHaveBeenCalled()
    expect(screen.getByRole('status')).toHaveTextContent('Your plan stays as it is.')
    expect(screen.getByRole('button', { name: 'Make it easier or harder' })).toHaveAttribute('aria-pressed', 'false')
    expect(screen.getByRole('button', { name: 'Make it easier or harder' })).toHaveFocus()
  })

  it('sets the three side by side for the weeks ahead, before any preview', async () => {
    const { levels, user } = await open()
    await user.click(await screen.findByText('Compare how long your runs get', { selector: 'summary' }))
    expect(screen.getByText(/in the weeks ahead of you, if you changed now/)).toBeVisible()
    expect(screen.getByRole('row', { name: 'Longest run 26 31 34' })).toBeVisible()
    expect(levels.preview).not.toHaveBeenCalled()
  })

  it('goes back from a preview to the choice, so another level can be looked at', async () => {
    const { levels, user } = await open()
    await pick(user, 'Easy')
    await user.click(await screen.findByRole('button', { name: 'Try another level' }))
    expect(screen.getByRole('radio', { name: 'Easy', checked: true })).toHaveFocus()
    await pick(user, 'Hard')
    expect(levels.preview).toHaveBeenLastCalledWith({ level: 'Hard', workouts: null })
    expect(levels.apply).not.toHaveBeenCalled()
  })

  it.each([
    ['is after the change starts', { date: '2026-10-27', movedFrom: null }, true],
    ['came from a day after it starts', { date: '2026-10-25', movedFrom: '2026-10-27' }, true],
    ['is over before it starts', { date: '2026-10-24', movedFrom: '2026-10-23' }, false],
  ])('says so when a run the runner moved %s', async (_, moved, said) => {
    const adjustment = { appliedOn: '2026-10-22', originalType: 'Easy' as const, originalTitle: 'Easy run', originalKm: 5, easyKm: null, ...moved }
    const { user } = await open(mediumPlan, { ...planFixture, adjustments: [adjustment] })
    await pick(user, 'Easy')
    await screen.findByRole('heading', { name: 'Easy plan' })
    expect(screen.queryAllByText('Runs you moved or shortened from then on go back to how the plan wrote them.')).toHaveLength(said ? 1 : 0)
  })

  it('can change only the workouts', async () => {
    const { levels, user } = await open()
    await user.click(await screen.findByText('Workout difficulty', { selector: 'summary' }))
    await user.click(within(screen.getByRole('group', { name: 'Workout difficulty' })).getByRole('radio', { name: 'Easy' }))
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    expect(levels.preview).toHaveBeenCalledExactlyOnceWith({ level: 'Medium', workouts: 'Easy' })
  })

  it('looks again when the plan moved on since, and says so', async () => {
    const { levels, user } = await open()
    const again = { ...easierPreview, token: 'M'.repeat(64), after: { ...easierPreview.after, longestRunKm: 24 } }
    levels.preview.mockResolvedValueOnce(easierPreview).mockResolvedValueOnce(again)
    levels.apply.mockRejectedValueOnce(new ApiError('Your plan has changed since you looked. Check the new weeks again.', 409))
    await pick(user, 'Easy')
    await user.click(await screen.findByRole('button', { name: 'Use this plan' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Your plan has changed since you looked. Check the new weeks again.')
    expect(screen.getByRole('row', { name: 'Longest run 31 24' })).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Use this plan' }))
    expect(levels.apply).toHaveBeenLastCalledWith({ level: 'Easy', workouts: null }, again.token)
  })

  it('keeps the choice when a harder plan is refused, with the reason', async () => {
    const { levels, user } = await open()
    levels.preview.mockRejectedValueOnce(new ApiError('There isn’t enough time to build up safely. You can still make it easier.', 400))
    await pick(user, 'Hard')
    expect(await screen.findByRole('alert')).toHaveTextContent('There isn’t enough time to build up safely.')
    expect(screen.getByRole('radio', { name: 'Hard', checked: true })).toBeVisible()
    await pick(user, 'Easy')
    expect(await screen.findByRole('heading', { name: 'Easy plan' })).toBeVisible()
  })

  it('gives the reason instead of the cards when nothing can change', async () => {
    await open({ ...mediumPlan, levels: null, canChange: false, whyNot: 'You’re too close to race day to change this now.' })
    expect(await screen.findByText('You’re too close to race day to change this now.')).toBeVisible()
    expect(screen.queryByRole('radio')).toBeNull()
  })

  it('offers a plan from before levels the choice, with nothing picked', async () => {
    const { user } = await open({ ...mediumPlan, level: null })
    expect(await screen.findByText(/Your plan was made before you could choose\. .*Nothing changes unless you say so\./)).toBeVisible()
    expect(screen.queryByRole('radio', { checked: true, name: /Easy|Medium|Hard/ })).toBeNull()
    expect(screen.queryByText('Your plan now')).toBeNull()
    expect(screen.getByRole('button', { name: 'Show what changes' })).toBeDisabled()
    await pick(user, 'Easy')
    expect(await screen.findByRole('heading', { name: 'Easy plan' })).toBeVisible()
  })

  it('can be tried again when the plan can’t be read', async () => {
    const levels = { get: vi.fn().mockRejectedValueOnce(new Error('We couldn’t reach Taperday.')).mockResolvedValue(mediumPlan), preview: vi.fn(), apply: vi.fn() }
    render(<ChangePlan plan={planFixture} today="2026-10-22" units="km" levels={levels} openLevels />)
    expect(await screen.findByRole('alert')).toHaveTextContent('We couldn’t reach Taperday.')
    await userEvent.setup().click(screen.getByRole('button', { name: 'Try again' }))
    expect(await screen.findByRole('radio', { name: 'Medium', checked: true })).toBeVisible()
  })

  it('isn’t offered for a plan that isn’t saved', () => {
    render(<ChangePlan plan={planFixture} today="2026-10-22" units="km" onReplan={vi.fn()} />)
    expect(screen.queryByText('Make it easier or harder')).toBeNull()
  })
})
