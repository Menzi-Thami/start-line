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
    reload: vi.fn().mockResolvedValue({ level: now.level, workouts: now.workouts }),
  }
  const user = userEvent.setup()
  render(<ChangePlan plan={plan} today="2026-10-22" units="km" levels={levels} onReplan={vi.fn()} />)
  await user.click(screen.getByText('Change my plan', { selector: 'summary' }))
  await user.click(screen.getByRole('button', { name: 'Make it easier or harder' }))
  return { levels, user }
}
const card = (level: string) => within(screen.getByRole('group', { name: 'How hard should your plan be?' })).getByRole('radio', { name: level })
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

  it('brings the plan and its level up to date before the new preview, when it changed somewhere else', async () => {
    const { levels, user } = await open()
    await pick(user, 'Easy')
    levels.apply.mockRejectedValueOnce(new ApiError('Your plan has changed since you looked. Check the new weeks again.', 409))
    levels.get.mockResolvedValue({ ...mediumPlan, level: 'Hard', workouts: 'Medium' })
    levels.reload.mockResolvedValue({ level: 'Hard', workouts: 'Medium' })
    levels.preview.mockRejectedValueOnce(new ApiError('Get back to normal training first, then change this.', 400))
    await user.click(await screen.findByRole('button', { name: 'Use this plan' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Get back to normal training first, then change this.')
    expect(card('Hard')).toHaveAccessibleDescription(/Your plan now/)
    expect(card('Medium')).not.toHaveAccessibleDescription(/Your plan now/)
    expect(card('Easy')).toBeChecked()
    expect(screen.getByText('Workout difficulty', { selector: 'summary' }).closest('details')).toHaveAttribute('open')
    expect(levels.reload.mock.invocationCallOrder[0]).toBeLessThan(levels.preview.mock.invocationCallOrder[1]!)
  })

  it.each([['no answer', 0], ['a conflict', 409], ['a server error', 503]])('finishes when %s hid a change that was saved', async (_, status) => {
    const { levels, user } = await open()
    await pick(user, 'Easy')
    levels.apply.mockRejectedValueOnce(new ApiError('We couldn’t reach Taperday.', status))
    levels.reload.mockResolvedValue({ level: 'Easy', workouts: null })
    await user.click(await screen.findByRole('button', { name: 'Use this plan' }))
    expect(await screen.findByText('Your plan has changed: easy plan from Mon 26 Oct.')).toBeVisible()
    expect(screen.queryByRole('alert')).toBeNull()
    expect(levels.apply).toHaveBeenCalledOnce()
    expect(levels.preview).toHaveBeenCalledOnce()
  })

  it('keeps the preview to try again when a lost change wasn’t saved, or nobody can say yet', async () => {
    const { levels, user } = await open()
    await pick(user, 'Easy')
    levels.apply.mockRejectedValue(new ApiError('We couldn’t reach Taperday.', 0))
    await user.click(await screen.findByRole('button', { name: 'Use this plan' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('We couldn’t reach Taperday.')
    expect(levels.get).toHaveBeenCalledTimes(2)
    levels.reload.mockRejectedValue(new ApiError('We couldn’t reach Taperday.', 0))
    await user.click(screen.getByRole('button', { name: 'Use this plan' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('We couldn’t reach Taperday.')
    expect(screen.getByRole('heading', { name: 'Easy plan' })).toBeVisible()
    expect(levels.preview).toHaveBeenCalledOnce()
  })

  it('asks to try again, rather than show cards for the old plan, when its level can’t be read', async () => {
    const { levels, user } = await open()
    await pick(user, 'Easy')
    levels.apply.mockRejectedValueOnce(new ApiError('Your plan has changed since you looked.', 409))
    levels.reload.mockResolvedValue({ level: 'Hard', workouts: null })
    levels.get.mockRejectedValueOnce(new Error('We couldn’t reach Taperday.')).mockResolvedValue({ ...mediumPlan, level: 'Hard' })
    await user.click(await screen.findByRole('button', { name: 'Use this plan' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('We couldn’t reach Taperday.')
    expect(screen.queryByRole('radio')).toBeNull()
    expect(screen.getByRole('button', { name: 'Try again' })).toHaveFocus()
    await user.click(screen.getByRole('button', { name: 'Try again' }))
    await screen.findByRole('group', { name: 'How hard should your plan be?' })
    expect(card('Hard')).toBeChecked()
    expect(card('Hard')).toHaveFocus()
  })

  it('takes the workouts of the card that’s picked, and says how to change them', async () => {
    const { levels, user } = await open({ ...mediumPlan, workouts: 'Hard' })
    const details = (await screen.findByText('Workout difficulty', { selector: 'summary' })).closest('details')
    const workouts = within(screen.getByRole('group', { name: 'Workout difficulty' }))
    expect(details).toHaveAttribute('open')
    expect(workouts.getByRole('radio', { name: 'Hard' })).toBeChecked()
    expect(screen.getByText(/^Your medium plan has hard workouts\./)).toBeVisible()
    await user.click(card('Easy'))
    expect(workouts.getByRole('radio', { name: 'Same as my plan' })).toBeChecked()
    expect(details).toHaveAttribute('open')
    // Their own card is the plan they have, workouts and all.
    await user.click(card('Medium'))
    expect(workouts.getByRole('radio', { name: 'Hard' })).toBeChecked()
    expect(screen.getByRole('button', { name: 'Show what changes' })).toBeDisabled()
    expect(screen.queryByText(/don’t include this choice/)).toBeNull()
    await pick(user, 'Easy')
    expect(levels.preview).toHaveBeenCalledExactlyOnceWith({ level: 'Easy', workouts: null })
  })

  it('keeps workouts the runner picked when they try another level', async () => {
    const { levels, user } = await open()
    await user.click(await screen.findByText('Workout difficulty', { selector: 'summary' }))
    await user.click(within(screen.getByRole('group', { name: 'Workout difficulty' })).getByRole('radio', { name: 'Easy' }))
    await pick(user, 'Hard')
    expect(levels.preview).toHaveBeenCalledExactlyOnceWith({ level: 'Hard', workouts: 'Easy' })
  })

  it.each([['a conflict', 409], ['no answer', 0]])('says the change wasn’t saved, in focus, when %s ends with a plan that can’t change', async (_, status) => {
    const { levels, user } = await open()
    await pick(user, 'Easy')
    levels.apply.mockRejectedValueOnce(new ApiError('That didn’t work.', status))
    levels.get.mockResolvedValue({ ...mediumPlan, canChange: false, whyNot: 'Get back to normal training first, then change this.' })
    await user.click(await screen.findByRole('button', { name: 'Use this plan' }))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('That didn’t work. Your change wasn’t saved.')
    expect(alert).toHaveFocus()
    expect(screen.getByText('Get back to normal training first, then change this.')).toBeVisible()
    expect(levels.preview).toHaveBeenCalledOnce()
  })

  it('says when the cards don’t have the workouts that were picked', async () => {
    const { user } = await open()
    await user.click(await screen.findByText('Workout difficulty', { selector: 'summary' }))
    expect(screen.queryByText(/don’t include this choice/)).toBeNull()
    await user.click(within(screen.getByRole('group', { name: 'Workout difficulty' })).getByRole('radio', { name: 'Easy' }))
    expect(screen.getByText('The figures above don’t include this choice. ‘Show what changes’ gives you the ones that do.')).toBeVisible()
  })

  it('keeps the way to an easier plan in sight when only the workouts can get easier', async () => {
    const { levels, user } = await open({ ...mediumPlan, level: 'Easy', workouts: 'Hard' })
    const summary = await screen.findByText('Workout difficulty', { selector: 'summary' })
    await user.click(summary)
    expect(summary.closest('details')).not.toHaveAttribute('open')
    levels.preview.mockRejectedValueOnce(new ApiError('Get back to normal training first, then change this. You can still make it easier.', 400))
    await pick(user, 'Medium')
    expect(await screen.findByRole('alert')).toHaveTextContent('You can still make it easier.')
    expect(summary.closest('details')).toHaveAttribute('open')
    expect(screen.getByText(/To make only the workouts easier, keep Easy and choose Easy here\./)).toBeVisible()
    await user.click(card('Easy'))
    await user.click(within(screen.getByRole('group', { name: 'Workout difficulty' })).getByRole('radio', { name: 'Easy' }))
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    expect(levels.preview).toHaveBeenLastCalledWith({ level: 'Easy', workouts: null })
  })

  it('shows a note about the level on its card and in the preview, whatever its code', async () => {
    const note = { code: 'hard-for-you', message: 'Hard is a big step from what you run now.' }
    const { levels, user } = await open({ ...mediumPlan, levels: mediumPlan.levels!.map((l) => l.level === 'Hard' ? { ...l, warnings: [note] } : l) })
    levels.preview.mockResolvedValueOnce({ ...easierPreview, level: 'Hard', warnings: [note] })
    await screen.findByRole('group', { name: 'How hard should your plan be?' })
    await user.click(card('Hard'))
    expect(screen.getByText(note.message)).toBeVisible()
    await pick(user, 'Hard')
    await screen.findByRole('heading', { name: 'Hard plan' })
    expect(screen.getByText(note.message)).toBeVisible()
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
    const levels = { get: vi.fn().mockRejectedValueOnce(new Error('We couldn’t reach Taperday.')).mockResolvedValue(mediumPlan), preview: vi.fn(), apply: vi.fn(), reload: vi.fn() }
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
