import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import type { ComponentProps } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { App } from '../../app/App'
import { AuthContext, type Auth } from '../../app/auth-context'
import { PlanView } from '../plan/PlanView'
import type { GeneratePlanRequest, Runner } from '../../lib/types'
import { easierPreview, mediumPlan } from '../../test/level-fixtures'
import { planFixture, server } from '../../test/server'
import { findPlanControl } from '../../test/user-navigation'

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(2026, 9, 22, 9))
})
afterEach(() => vi.useRealTimers())

const runner = { id: 'level-runner', displayName: 'Thandi', timeZone: 'Africa/Johannesburg', units: 'Kilometres', needsPrivacyConsent: false } as Runner
const auth: Auth = { enabled: true, loading: false, account: { name: 'Thandi', email: 'level@example.test' }, error: null, signIn: vi.fn(), signUp: vi.fn(), signOut: vi.fn(), getToken: async () => 'test-token' }

// Controlled account contract, not the live API.
function account(savedInputs: Partial<GeneratePlanRequest>) {
  let inputs: GeneratePlanRequest = { raceSlug: null, raceName: 'Parkrun PB', distanceKm: 5, raceDate: '2026-12-13', goalTime: '00:24:30', runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'], longRunDay: 'Sunday', currentWeeklyKm: null, experience: 'Regular', planFrom: '2026-10-08', strengthDays: [], ...savedInputs }
  const seen: { applied: unknown[]; saves: GeneratePlanRequest[] } = { applied: [], saves: [] }
  const summary = { id: 'plan-1', name: 'Parkrun PB', raceName: 'Parkrun PB', raceDate: '2026-12-13', createdAt: '2026-10-08T09:00:00Z', status: 'Active' }
  const saved = () => ({ ...summary, inputs, plan: planFixture, coaching: [], answers: 'stamp' })
  server.use(
    http.get('*/api/v1/me', () => HttpResponse.json(runner)),
    http.get('*/api/v1/me/plans', () => HttpResponse.json([summary])),
    http.get('*/api/v1/me/plans/:id', () => HttpResponse.json(saved())),
    http.post('*/api/v1/me/plans/:id/coach', () => HttpResponse.json(saved())),
    http.get('*/api/v1/me/plans/:id/level', () => HttpResponse.json({ ...mediumPlan, level: inputs.level ?? null, workouts: inputs.workouts ?? null })),
    http.post('*/api/v1/me/plans/:id/level/preview', () => HttpResponse.json(easierPreview)),
    http.post('*/api/v1/me/plans/:id/level/apply', async ({ request }) => {
      const body = await request.json() as { level: 'Easy'; workouts: null }
      seen.applied.push(body)
      inputs = { ...inputs, version: 5, level: body.level, workouts: body.workouts, levelFrom: '2026-10-26', levelFromKm: 24, levelFromLongKm: 8 }
      return HttpResponse.json(saved())
    }),
    http.get('*/api/v1/me/personal-coach', () => new HttpResponse(null, { status: 404 })),
    http.get('*/api/v1/me/private-coach-pilot', () => new HttpResponse(null, { status: 404 })),
    http.post('*/api/v1/me/plans', async ({ request }) => {
      inputs = (await request.json() as { plan: GeneratePlanRequest }).plan
      seen.saves.push(inputs)
      return HttpResponse.json(summary, { status: 201 })
    }),
  )
  render(<AuthContext.Provider value={auth}><App /></AuthContext.Provider>)
  return seen
}

const facts = () => within(document.querySelector<HTMLElement>('.plan-facts')!)

describe('the level of a saved plan', () => {
  it('goes from the plan’s answers to the preview, and only then changes the plan', async () => {
    const seen = account({ version: 5, level: 'Medium' })
    const user = userEvent.setup()
    await findPlanControl('Delete plan')
    expect(facts().getByText('Medium plan')).toBeVisible()

    await user.click(screen.getByRole('button', { name: 'Edit plan' }))
    expect(await screen.findByText('Medium plan.')).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Change my plan' }))

    await user.click(within(await screen.findByRole('group', { name: 'How hard should your plan be?' })).getByRole('radio', { name: 'Easy' }))
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    expect(await screen.findByRole('heading', { name: 'Easy plan' })).toBeVisible()
    expect(seen.applied).toEqual([])
    expect(facts().getByText('Medium plan')).toBeVisible()

    await user.click(screen.getByRole('button', { name: 'Use this plan' }))
    await waitFor(() => expect(facts().getByText('Easy plan')).toBeVisible())
    expect(seen.applied).toEqual([{ level: 'Easy', workouts: null, token: easierPreview.token }])
    expect(screen.getByText('Your plan has changed: easy plan from Mon 26 Oct.')).toBeVisible()
    // The change has its own request: the ordinary save never carries one.
    expect(seen.saves).toEqual([])
  })

  it('stays put, with where it changed over, when something else is edited', async () => {
    const seen = account({ version: 5, level: 'Hard', workouts: 'Medium', levelFrom: '2026-10-19', levelFromKm: 24, levelFromLongKm: 8 })
    const user = userEvent.setup()
    await findPlanControl('Delete plan')
    expect(facts().getByText('Hard plan, medium workouts')).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Edit plan' }))
    await user.type(await screen.findByLabelText(/normal week/), '30')
    await user.click(screen.getByRole('button', { name: 'Build my plan' }))
    await waitFor(() => expect(seen.saves).toHaveLength(1))
    expect(seen.saves[0]).toMatchObject({ version: 5, level: 'Hard', workouts: 'Medium', levelFrom: '2026-10-19', levelFromKm: 24, levelFromLongKm: 8, currentWeeklyKm: 30 })
  })

  it('isn’t shown for a plan from before levels', async () => {
    account({ version: 4 })
    await findPlanControl('Delete plan')
    expect(facts().queryByText(/(Easy|Medium|Hard) plan/)).toBeNull()
  })

  it('is neither shown nor offered on a plan a coach sets', async () => {
    const levels = { get: vi.fn().mockResolvedValue(mediumPlan), preview: vi.fn(), apply: vi.fn() }
    const coach = { entries: [], notes: [], adjustments: { levels } } as unknown as ComponentProps<typeof PlanView>['coach']
    const view = (isPrivate: boolean) => <PlanView plan={{ ...planFixture, isPrivate }} today="2026-10-22" units="km" shareUrl="https://example.test/plan" levelFact="Medium plan" coach={coach} />
    const { unmount } = render(view(false))
    // The same page for the runner's own plan has both, so their absence below means something.
    expect(facts().getByText('Medium plan')).toBeVisible()
    expect(screen.getByText('Make it easier or harder')).toBeInTheDocument()
    unmount()
    render(view(true))
    expect(facts().queryByText('Medium plan')).toBeNull()
    expect(screen.queryByText('Make it easier or harder')).toBeNull()
  })
})
