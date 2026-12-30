import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'
import type { PlanInputs } from '../../lib/plan-url'
import type { GeneratePlanRequest } from '../../lib/types'
import { levelGuide, levelGuideAlike } from '../../test/level-fixtures'
import { racesFixture, server } from '../../test/server'
import { BuilderForm, type FieldErrors } from '../builder/BuilderForm'
import { EffortTable } from './EffortTable'

const inputs: PlanInputs = { raceSlug: 'two-oceans-ultra-2027', goalSeconds: 21600, runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'], longRunDay: 'Sunday', experience: 'Regular', strengthDays: [], planFrom: '2026-10-08', version: 5, level: 'Medium' }

/** The wizard on its Review step. An unsaved plan's answers land there, with everything still open to change. */
function review({ initial = inputs, saved = false, current, units = 'km' as 'km' | 'mi', onChangeLevel, serverErrors = {} }: { initial?: PlanInputs | null; saved?: boolean; current?: PlanInputs | null; units?: 'km' | 'mi'; onChangeLevel?: () => void; serverErrors?: FieldErrors } = {}) {
  const onSubmit = vi.fn()
  const props = { races: { kind: 'ready' as const, races: racesFixture }, onRetryRaces: vi.fn(), initial, saved, current, units, busy: false, today: '2026-10-28', onSubmit, onChangeLevel }
  const view = render(<BuilderForm {...props} serverErrors={serverErrors} />)
  const know = (next: Partial<typeof props>) => view.rerender(<BuilderForm {...props} {...next} serverErrors={serverErrors} />)
  return { onSubmit, user: userEvent.setup(), know, refuse: (errors: FieldErrors) => view.rerender(<BuilderForm {...props} initial={null} saved={false} serverErrors={errors} />) }
}

const levels = () => within(screen.getByRole('group', { name: 'How hard should your plan be?' }))
const answerWith = (reply: () => Response | Promise<Response>) => {
  const asked: GeneratePlanRequest[] = []
  server.use(http.post('*/api/v1/plans/levels', async ({ request }) => { asked.push(await request.json() as GeneratePlanRequest); return reply() }))
  return asked
}
const build = (user: ReturnType<typeof userEvent.setup>) => user.click(screen.getByRole('button', { name: 'Build my plan' }))
const WAIT = { timeout: 3000 }

describe('How hard should your plan be?', () => {
  it('starts on Medium, and says which one suits the runner without picking it for them', async () => {
    answerWith(() => HttpResponse.json(levelGuide))
    const { user, onSubmit } = review()
    expect(levels().getAllByRole('radio')).toHaveLength(3)
    expect(levels().getByRole('radio', { name: 'Medium' })).toBeChecked()

    expect(await screen.findByText('Suggested for you', {}, WAIT)).toBeVisible()
    const hard = levels().getByRole('radio', { name: 'Hard' })
    expect(hard).toHaveAccessibleDescription(/Suggested for you.*You already run about 60 km a week/)
    expect(hard).toHaveAccessibleDescription(/Longest run 34 km, biggest week 78 km, up to 2 hard days a week\./)
    expect(hard).not.toBeChecked()
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ version: 5, level: 'Medium' })
    expect(onSubmit.mock.calls[0]![0].workouts).toBeUndefined()
  })

  it('sets the three side by side, in the runner’s own distances', async () => {
    const asked = answerWith(() => HttpResponse.json(levelGuide))
    const { user } = review()
    const summary = await screen.findByText('Compare how long your runs get', { selector: 'summary' }, WAIT)
    expect(summary.closest('details')).not.toHaveAttribute('open')
    await user.click(summary)
    const table = screen.getByRole('table', { name: /Distances in kilometres/ })
    expect(within(table).getAllByRole('row').map((row) => [...row.children].map((c) => c.textContent))).toEqual([
      ['Kind of run', 'Easy', 'Medium', 'Hard'],
      ['Longest run', '26', '31', '34'],
      ['Everyday runs', '8', '11', '14'],
      ['Recovery runs', '6', '8', '10'],
      ['Tempo runs', '9', '12', '16'],
      ['Intervals', '8', '11', '13.5'],
      ['Hard days a week', '1', '2', '2'],
      ['Biggest week', '48', '63.5', '78'],
    ])
    // Picking a level is not a new question: the answer already covers all three.
    await user.click(levels().getByRole('radio', { name: 'Hard' }))
    expect(screen.getByText(/long runs stop at 3 h 30 min/)).toBeVisible()
    expect(screen.queryByText('Your plan starts next Monday.')).toBeNull()
    await new Promise((resolve) => setTimeout(resolve, 700))
    expect(asked).toHaveLength(1)
    expect(screen.getByRole('table')).toBeVisible()
  })

  it('says when a level comes out the same for this runner, whichever is picked, and promises no more than the figures', async () => {
    answerWith(() => HttpResponse.json(levelGuideAlike))
    const { user } = review()
    expect(levels().getByRole('radio', { name: 'Hard' })).toHaveAccessibleDescription(/up to three hard days a week/)
    expect(await screen.findByText('About the same as Medium for you.', {}, WAIT)).toBeVisible()
    const hard = levels().getByRole('radio', { name: 'Hard' })
    expect(hard).toHaveAccessibleDescription(/^Longest run 14 km, biggest week 30\.5 km, up to 2 hard days a week\.\s*About the same as Medium for you\.$/)
    expect(levels().getByRole('radio', { name: 'Easy' })).toHaveAccessibleDescription('Longest run 12 km, biggest week 24 km, no hard days.')
    await user.click(screen.getByText('Compare how long your runs get', { selector: 'summary' }))
    expect(screen.getByRole('row', { name: 'Hard days a week None 2 2' })).toBeVisible()
  })

  it('says only the distances match when one has more hard days, and what a third hard day is', async () => {
    const [easy, medium, hard] = levelGuideAlike.levels
    answerWith(() => HttpResponse.json({ ...levelGuideAlike, levels: [easy, medium, { ...hard!, effort: { ...hard!.effort, hardDays: 3 } }] }))
    review()
    expect(await screen.findByText('About the same distances as Medium for you.', {}, WAIT)).toBeVisible()
    expect(levels().getByRole('radio', { name: 'Hard' })).toHaveAccessibleDescription(/up to 3 hard days a week/)
    expect(screen.getByText('A long run with faster running in it counts as a hard day.')).toBeInTheDocument()
  })

  it('keeps an open comparison open while an answer changes, without old figures beside it', async () => {
    let fail = false
    answerWith(() => fail ? new HttpResponse(null, { status: 429 }) : HttpResponse.json(levelGuide))
    const { user } = review()
    const summary = await screen.findByText('Compare how long your runs get', { selector: 'summary' }, WAIT)
    await user.click(summary)
    await user.type(screen.getByLabelText(/normal week/), '35')
    expect(summary.closest('details')).toHaveAttribute('open')
    expect(screen.getByText('Working it out…')).toBeVisible()
    expect(screen.queryByRole('table')).toBeNull()
    expect(await screen.findByRole('table', {}, WAIT)).toBeVisible()
    fail = true
    await user.type(screen.getByLabelText(/normal week/), '0')
    expect(await screen.findByText('We can’t compare the three just now. You can still pick one.', {}, WAIT)).toBeVisible()
    expect(summary.closest('details')).toHaveAttribute('open')
  })

  it.each([
    ['the request fails', () => new HttpResponse(null, { status: 500 })],
    ['the answer makes no sense', () => HttpResponse.json({ suggested: 'Hard', levels: [{}] })],
  ])('hides only the help when %s', async (_, reply) => {
    const asked = answerWith(reply)
    const { user, onSubmit } = review()
    await waitFor(() => expect(asked).toHaveLength(1), WAIT)
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(screen.queryByText('Suggested for you')).toBeNull()
    expect(screen.queryByText('Compare how long your runs get')).toBeNull()
    await user.click(levels().getByRole('radio', { name: 'Easy' }))
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ level: 'Easy' })
  })

  it('asks how far they run now just above it, and never needs an answer', async () => {
    const { user, onSubmit } = review()
    const distance = screen.getByLabelText(/How many kilometres do you run in a normal week\?/)
    expect(distance).toHaveAccessibleDescription('Leave it blank if you’re not sure. We’ll start gently.')
    expect(distance.closest('details')).toBeNull()
    expect(distance.compareDocumentPosition(levels().getByRole('radio', { name: 'Easy' })) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
    await user.type(distance, '40')
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ currentWeeklyKm: 40 })
  })

  it('keeps a different level for the workouts under More options', async () => {
    const asked = answerWith(() => HttpResponse.json(levelGuide))
    const { user, onSubmit } = review()
    expect(screen.getByText('More options', { selector: 'summary' }).closest('details')).not.toHaveAttribute('open')
    await user.click(screen.getByText('More options', { selector: 'summary' }))
    const workouts = within(screen.getByRole('group', { name: 'Workout difficulty' }))
    expect(workouts.getByRole('radio', { name: 'Same as my plan' })).toBeChecked()
    await user.click(workouts.getByRole('radio', { name: 'Medium' }))
    await user.click(levels().getByRole('radio', { name: 'Hard' }))
    await waitFor(() => expect(asked.at(-1)).toMatchObject({ level: 'Easy', workouts: 'Medium' }), WAIT)
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ level: 'Hard', workouts: 'Medium' })
    // The same as the plan is no choice at all.
    await user.click(workouts.getByRole('radio', { name: 'Hard' }))
    await build(user)
    expect(onSubmit.mock.calls[1]![0].workouts).toBeUndefined()
  })

  it('keeps what was worked out about the runner out of the answers, the link and this device', async () => {
    answerWith(() => HttpResponse.json(levelGuide))
    const { user, onSubmit } = review()
    await screen.findByText('Suggested for you', {}, WAIT)
    await user.click(levels().getByRole('radio', { name: 'Hard' }))
    await build(user)
    const kept = [JSON.stringify(onSubmit.mock.calls), window.location.href, JSON.stringify({ ...localStorage }), JSON.stringify({ ...sessionStorage })].join()
    expect(kept).toContain('"level":"Hard"')
    expect(kept).not.toMatch(/suggest|biggestWeek|longestRun|60 km|\b34\b|\b78\b/)
  })

  it('reads in miles for a runner who uses them', async () => {
    answerWith(() => HttpResponse.json(levelGuide))
    const { user } = review({ units: 'mi' })
    expect(screen.getByLabelText(/How many miles do you run in a normal week\?/)).toBeVisible()
    expect(await screen.findByText(/You already run about 37.3 mi a week/, {}, WAIT)).toBeVisible()
    await user.click(screen.getByText('Compare how long your runs get', { selector: 'summary' }))
    expect(screen.getByRole('row', { name: 'Longest run 16.2 19.3 21.1' })).toBeVisible()
  })

  it('puts the API’s complaint about a level beside the levels', () => {
    review({ serverErrors: { level: 'That level isn’t one we know.' } })
    expect(screen.getByRole('group', { name: 'How hard should your plan be?' })).toHaveAccessibleDescription('That level isn’t one we know.')
  })
})

describe('the level of a plan that’s already saved', () => {
  const changedOver: PlanInputs = { ...inputs, level: 'Hard', workouts: 'Medium', levelFrom: { date: '2026-10-19', km: 40, longKm: 16 } }

  it('is only words here, with the way to Change my plan', async () => {
    const onChangeLevel = vi.fn()
    const { user, onSubmit } = review({ initial: changedOver, saved: true, onChangeLevel })
    expect(screen.queryByRole('group', { name: 'How hard should your plan be?' })).toBeNull()
    expect(screen.getByText('Hard plan, medium workouts.').parentElement).toHaveTextContent('Hard plan, medium workouts. To change it, use Change my plan.')
    // Any other edit carries the level and where it changed over, untouched.
    await user.type(screen.getByLabelText(/normal week/), '40')
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ version: 5, level: 'Hard', workouts: 'Medium', levelFrom: changedOver.levelFrom, currentWeeklyKm: 40 })
  })

  it('leads straight there when nothing here changed', async () => {
    const onChangeLevel = vi.fn()
    const { user } = review({ initial: changedOver, saved: true, current: changedOver, onChangeLevel })
    // Changed and changed back is nothing changed.
    await user.type(screen.getByLabelText(/normal week/), '4')
    await user.clear(screen.getByLabelText(/normal week/))
    await user.click(screen.getByRole('button', { name: 'Change my plan' }))
    expect(onChangeLevel).toHaveBeenCalledOnce()
    expect(screen.queryByRole('button', { name: 'Leave without saving' })).toBeNull()
  })

  it('asks before leaving answers that aren’t saved', async () => {
    const onChangeLevel = vi.fn()
    const { user } = review({ initial: changedOver, saved: true, current: changedOver, onChangeLevel })
    const distance = screen.getByLabelText(/normal week/)
    // Not even a number yet, and still theirs to lose.
    await user.type(distance, '4o')
    await user.click(screen.getByRole('button', { name: 'Change my plan' }))
    expect(onChangeLevel).not.toHaveBeenCalled()
    expect(screen.getByRole('alert')).toHaveTextContent('Your changes here aren’t saved yet. To keep them, choose Build my plan first.')
    await user.click(screen.getByRole('button', { name: 'Keep my changes' }))
    expect(screen.queryByRole('alert')).toBeNull()
    expect(screen.getByRole('button', { name: 'Change my plan' })).toHaveFocus()
    expect(distance).toHaveValue('4o')
    await user.click(screen.getByRole('button', { name: 'Change my plan' }))
    await user.click(screen.getByRole('button', { name: 'Leave without saving' }))
    expect(onChangeLevel).toHaveBeenCalledOnce()
  })

  it('doesn’t ask over a level alone, as that’s chosen there', async () => {
    const onChangeLevel = vi.fn()
    const { user } = review({ initial: { ...inputs, level: 'Easy' }, current: changedOver, onChangeLevel })
    await user.click(screen.getByRole('button', { name: 'Change my plan' }))
    expect(onChangeLevel).toHaveBeenCalledOnce()
  })

  it('stays the plan it was when saving is refused and the plan is no longer behind the form', async () => {
    const { user, onSubmit, refuse } = review({ initial: { ...changedOver, version: 5 }, saved: true })
    refuse({ currentKm: 'Enter 300 or less.' })
    expect(screen.queryByRole('group', { name: 'How hard should your plan be?' })).toBeNull()
    await user.type(screen.getByLabelText(/normal week/), '30')
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ planFrom: inputs.planFrom, level: 'Hard', levelFrom: changedOver.levelFrom })
  })

  it('keeps an older plan’s version, and says where to choose', async () => {
    const { user, onSubmit } = review({ initial: { ...inputs, version: 4, level: undefined }, saved: true })
    expect(screen.getByText(/To choose how hard your plan is, use/)).toBeVisible()
    await user.type(screen.getByLabelText(/normal week/), '40')
    await build(user)
    expect(onSubmit.mock.calls[0]![0].version).toBe(4)
    expect(onSubmit.mock.calls[0]![0]).not.toHaveProperty('level')
  })

  it('is kept for answers to the same race that aren’t the saved ones, even from an empty form', async () => {
    // Another goal and level, from a link or a comparison of goals.
    const { user, onSubmit } = review({ initial: { ...inputs, goalSeconds: 20000, level: 'Easy' }, current: changedOver })
    expect(screen.getByText('Hard plan, medium workouts.')).toBeVisible()
    await user.type(screen.getByLabelText(/normal week/), '40')
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ goalSeconds: 20000, version: 5, level: 'Hard', workouts: 'Medium', levelFrom: changedOver.levelFrom })
  })

  it('isn’t settled before the account has said what the saved plan is', async () => {
    const { user, onSubmit, know } = review({ initial: { ...inputs, level: 'Easy' } })
    expect(levels().getByRole('radio', { name: 'Easy' })).toBeChecked()
    know({ current: { ...inputs, version: 4, level: undefined } })
    expect(screen.queryByRole('group', { name: 'How hard should your plan be?' })).toBeNull()
    expect(screen.getByText(/To choose how hard your plan is, use/)).toBeVisible()
    // Strength days alone still go with the plan that's saved, not with the level of the link.
    await user.click(screen.getByText('More options', { selector: 'summary' }))
    await user.click(within(screen.getByRole('group', { name: /Strength and mobility days/ })).getByRole('checkbox', { name: /Mon/ }))
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ version: 4, strengthDays: ['Monday'] })
    expect(onSubmit.mock.calls[0]![0]).not.toHaveProperty('level')
  })

  it('comes back with the race when the runner changes it and changes it back', async () => {
    const elsewhere: PlanInputs = { ...inputs, raceSlug: 'comrades-marathon-2027' }
    const { user, onSubmit } = review({ initial: elsewhere, current: { ...inputs, version: 4, level: undefined } })
    expect(levels().getByRole('radio', { name: 'Medium' })).toBeChecked()
    await user.click(screen.getByRole('button', { name: 'Change race' }))
    await user.click(screen.getByRole('radio', { name: /Two Oceans/ }))
    for (let step = 0; step < 3; step++) await user.click(screen.getByRole('button', { name: 'Continue' }))
    expect(screen.queryByRole('group', { name: 'How hard should your plan be?' })).toBeNull()
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ raceSlug: inputs.raceSlug, version: 4 })
  })

  it.each([['2026-11-02', true], ['2026-10-26', false]])('says when other changes start, while a change of level from %s is still to come', (date, said) => {
    review({ initial: { ...changedOver, levelFrom: { ...changedOver.levelFrom!, date } }, saved: true })
    expect(screen.queryAllByText('You changed how hard your plan is this week, so other changes start on Monday 2 November 2026 too.')).toHaveLength(said ? 1 : 0)
  })

  it('can be chosen again for another race, starting from the level they had', async () => {
    const { user, onSubmit } = review({ initial: changedOver, saved: true })
    await user.click(screen.getByRole('button', { name: 'Change race' }))
    await user.click(screen.getByRole('radio', { name: /Comrades/ }))
    for (let step = 0; step < 3; step++) await user.click(screen.getByRole('button', { name: 'Continue' }))
    expect(levels().getByRole('radio', { name: 'Hard' })).toBeChecked()
    await build(user)
    expect(onSubmit.mock.calls[0]![0]).toMatchObject({ raceSlug: expect.stringContaining('comrades'), version: 5, level: 'Hard', workouts: 'Medium' })
    expect(onSubmit.mock.calls[0]![0].levelFrom).toBeUndefined()
  })
})

describe('the table of runs', () => {
  it('leaves out a kind of run no plan has, and says None where only one lacks it', () => {
    const [easy, medium, hard] = levelGuide.levels
    render(<EffortTable units="km" columns={[
      { title: 'Easy', effort: { ...easy!.effort, intervalsKm: null, recoveryKm: null } },
      { title: 'Medium', effort: { ...medium!.effort, recoveryKm: null } },
      { title: 'Hard', effort: { ...hard!.effort, recoveryKm: null } },
    ]} />)
    expect(screen.queryByRole('rowheader', { name: 'Recovery runs' })).toBeNull()
    expect(screen.getByRole('row', { name: /^Intervals/ })).toHaveTextContent('Intervals–None1113.5')
  })
})
