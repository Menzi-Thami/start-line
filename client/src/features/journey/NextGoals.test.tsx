import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff, type Auth } from '../../app/auth-context'
import type { NextGoals as Goals } from '../../lib/types'
import { server } from '../../test/server'
import { BuilderForm } from '../builder/BuilderForm'
import { NextGoals } from './NextGoals'
import { presetFor } from './next-plan'

const auth: Auth = { ...accountsOff, enabled: true, account: { name: 'Thandi', email: 'qa@example.test' }, getToken: () => Promise.resolve('token') }
const goal = (distanceKm: number, time: string, feasibility: 'Realistic' | 'Ambitious' | 'Aggressive' | 'BigReach', isMilestone = false) => ({ distanceKm, goal: time, feasibility, isMilestone })
const data: Goals = {
  raceName: 'Synthetic Marathon', distanceKm: 42.195, finishTime: '04:07:30', raceDate: '2027-02-21',
  goals: {
    recommended: goal(42.195, '04:00:00', 'Ambitious', true),
    sameDistance: [goal(42.195, '04:05:00', 'Realistic'), goal(42.195, '04:00:00', 'Ambitious', true), goal(42.195, '03:50:00', 'Aggressive'), goal(42.195, '03:45:00', 'BigReach')],
    otherDistances: [goal(21.0975, '01:56:00', 'Realistic')], weeks: 16, startOn: '2027-03-22',
  },
  defaults: { runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'], longRunDay: 'Sunday', strengthDays: ['Monday'], experience: 'Regular', currentWeeklyKm: 38.4 },
}

const show = (body: Goals) => {
  server.use(http.get('*/api/v1/me/journey/next-goals', () => HttpResponse.json(body)))
  const onStart = vi.fn()
  render(<AuthContext.Provider value={auth}><NextGoals units="km" today="2027-02-25" onStart={onStart} /></AuthContext.Provider>)
  return onStart
}

describe('goals after a race', () => {
  it('recommends one, says how big an ask each is, and starts the plan the runner picks', async () => {
    const onStart = show(data)
    const card = await screen.findByRole('region', { name: 'You finished in 4:07:30.' })
    expect(within(card).getByRole('radio', { name: /4:00:00 Recommended/ })).toBeChecked()
    expect(card).toHaveTextContent('16 weeks, 4 runs a week')
    for (const word of ['Realistic', 'Ambitious', 'Aggressive', 'Big reach']) expect(within(card).getAllByText(word).length).toBeGreaterThan(0)

    const user = userEvent.setup()
    await user.click(within(card).getByRole('radio', { name: /4:05:00/ }))
    await user.click(within(card).getByRole('button', { name: 'Build my next plan' }))
    expect(onStart).toHaveBeenCalledWith(expect.objectContaining({ distanceKm: 42.195, goalSeconds: 14700, startOn: '2027-03-22', raceDate: '2027-07-11', currentWeeklyKm: 38.4 }))
  })

  it('shows nothing without a finish time to go by', async () => {
    show({})
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(screen.queryByRole('region')).not.toBeInTheDocument()
  })

  it('leaves out a result too old to say how fast the runner is now', () => {
    expect(presetFor(data.goals!.recommended, data, '2027-04-01').recent).toEqual({ km: 42.195, seconds: 14850, date: '2027-02-21' })
    expect(presetFor(data.goals!.recommended, data, '2027-05-01').recent).toBeUndefined()
  })
})

describe('the plan that follows on', () => {
  it('starts as hard as the last one, without where that one changed over', async () => {
    const levels = (defaults: Goals['defaults']) => presetFor(data.goals!.recommended, { ...data, defaults }, '2027-04-01')
    expect(levels({ ...data.defaults!, level: 'Hard', workouts: 'Medium' })).toMatchObject({ level: 'Hard', workouts: 'Medium' })
    expect(levels({ ...data.defaults!, level: 'Hard', workouts: 'Medium' })).not.toHaveProperty('levelFrom')
    // A last plan from before levels says nothing, so the next one is Medium like any other.
    expect(levels(data.defaults).level ?? null).toBeNull()

    render(<BuilderForm races={{ kind: 'ready', races: [] }} onRetryRaces={vi.fn()} initial={null} preset={levels({ ...data.defaults!, level: 'Hard', workouts: 'Medium' })}
      units="km" busy={false} serverErrors={{}} today="2027-03-01" onSubmit={vi.fn()} />)
    for (let step = 0; step < 3; step++) await userEvent.setup().click(screen.getByRole('button', { name: 'Continue' }))
    expect(within(screen.getByRole('group', { name: 'How hard should your plan be?' })).getByRole('radio', { name: 'Hard' })).toBeChecked()
    expect(within(screen.getByRole('group', { name: 'Workout difficulty', hidden: true })).getByRole('radio', { name: 'Medium', hidden: true })).toBeChecked()
  })

  it('starts at the race with everything else filled in, checks the goal, and lets the runner pick another', async () => {
    const asked: { goalTime: string; recentResultKm: number }[] = []
    server.use(http.post('*/api/v1/plans/goal', async ({ request }) => {
      asked.push(await request.json() as typeof asked[number])
      return HttpResponse.json({
        verdict: 'Stretch', summary: 'It needs most of the training to go to plan.', reasons: [], suggestedGoal: null, fitnessToday: '04:07:30', feasibility: 'Ambitious',
        factors: [{ kind: 'Speed', level: 'Developing' }, { kind: 'PreparationTime', level: 'Good' }],
        options: [{ goal: '04:05:00', feasibility: 'Realistic' }, { goal: '04:00:00', feasibility: 'Ambitious' }], steps: [],
      })
    }))
    const onSubmit = vi.fn()
    render(<BuilderForm races={{ kind: 'ready', races: [] }} onRetryRaces={vi.fn()} initial={null} preset={presetFor(data.goals!.recommended, data, '2027-02-25')} units="km" busy={false} serverErrors={{}} today="2027-02-25" onSubmit={onSubmit} />)
    const user = userEvent.setup()
    expect(screen.getByText(/filled in from your last plan/)).toBeInTheDocument()
    for (let step = 0; step < 3; step++) await user.click(screen.getByRole('button', { name: 'Continue' }))

    const card = await screen.findByRole('region', { name: 'Your goal is ambitious' }, { timeout: 3000 })
    expect(card).toHaveTextContent('Time to preparePlenty')
    expect(asked[0]).toMatchObject({ goalTime: '04:00:00', recentResultKm: 42.195, distanceKm: 42.195, startOn: '2027-03-22' })
    expect(screen.getByLabelText(/How many kilometres do you run in a normal week/)).toHaveValue('38.4')
    expect(screen.getByLabelText(/How many kilometres do you run in a normal week/)).toHaveAccessibleDescription(/what you recorded each week before your race/)
    await user.click(within(card).getByText('Compare other goals'))
    await user.click(within(card).getByRole('button', { name: 'Choose 4:05:00, realistic' }))
    await user.click(screen.getByRole('button', { name: 'Build my plan' }))
    expect(onSubmit).toHaveBeenCalledWith(expect.objectContaining({ goalSeconds: 14700, distanceKm: 42.195, currentWeeklyKm: 38.4, strengthDays: ['Monday'] }))
  })

  it.each([[], {}, null, { verdict: 'Stretch' }])('carries on without the goal check when its answer makes no sense: %j', async (answer) => {
    let asked = 0
    server.use(http.post('*/api/v1/plans/goal', () => { asked++; return HttpResponse.json(answer) }))
    render(<BuilderForm races={{ kind: 'ready', races: [] }} onRetryRaces={vi.fn()} initial={null} preset={presetFor(data.goals!.recommended, data, '2027-02-25')} units="km" busy={false} serverErrors={{}} today="2027-02-25" onSubmit={vi.fn()} />)
    const user = userEvent.setup()
    for (let step = 0; step < 3; step++) await user.click(screen.getByRole('button', { name: 'Continue' }))
    await waitFor(() => expect(asked).toBe(1), { timeout: 3000 })
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(screen.getByRole('button', { name: 'Build my plan' })).toBeEnabled()
  })

  it('asks for a recent race when there is nothing to judge the goal by, and never stops the build', async () => {
    const preset = { ...presetFor(data.goals!.recommended, data, '2027-02-25'), strengthDays: [], currentWeeklyKm: undefined, recent: undefined }
    render(<BuilderForm races={{ kind: 'ready', races: [] }} onRetryRaces={vi.fn()} initial={null} preset={preset} units="km" busy={false} serverErrors={{}} today="2027-02-25" onSubmit={vi.fn()} />)
    const user = userEvent.setup()
    for (let step = 0; step < 3; step++) await user.click(screen.getByRole('button', { name: 'Continue' }))
    await user.click(await screen.findByRole('button', { name: 'Add a recent race' }, { timeout: 3000 }))
    expect(screen.getByLabelText('A recent race or time trial')).toBeVisible()
    // Nothing reliable to fill the distance in from: it's asked for, never guessed.
    const distance = screen.getByLabelText(/How many kilometres do you run in a normal week/)
    expect(distance).toHaveValue('')
    expect(distance).toHaveAccessibleDescription(/Too few of your runs had a distance/)
    expect(screen.getByRole('button', { name: 'Build my plan' })).toBeEnabled()
  })
})
