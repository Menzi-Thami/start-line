import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import type { ComponentProps } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { App } from '../../app/App'
import { AuthContext, type Auth } from '../../app/auth-context'
import { PlanView } from '../plan/PlanView'
import { fromRequest, toSearchParams } from '../../lib/plan-url'
import type { GeneratePlanRequest, Runner } from '../../lib/types'
import { easierPreview, mediumPlan } from '../../test/level-fixtures'
import { planFixture, server } from '../../test/server'
import { findPlanControl } from '../../test/user-navigation'

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(2026, 9, 22, 9))
})
afterEach(() => {
  vi.useRealTimers()
  window.history.replaceState(null, '', '/')
})

const runner = { id: 'level-runner', displayName: 'Thandi', timeZone: 'Africa/Johannesburg', units: 'Kilometres', needsPrivacyConsent: false } as Runner
const auth: Auth = { enabled: true, loading: false, account: { name: 'Thandi', email: 'level@example.test' }, error: null, signIn: vi.fn(), signUp: vi.fn(), signOut: vi.fn(), getToken: async () => 'test-token' }

const answers = (over: Partial<GeneratePlanRequest>): GeneratePlanRequest => ({ raceSlug: null, raceName: 'Parkrun PB', distanceKm: 5, raceDate: '2026-12-13', goalTime: '00:24:30', runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'], longRunDay: 'Sunday', currentWeeklyKm: null, experience: 'Regular', planFrom: '2026-10-08', strengthDays: [], ...over })
/** Opens a plan link, as from a bookmark or another device. */
const follow = (over: Partial<GeneratePlanRequest>) => window.history.replaceState(null, '', `/?${toSearchParams(fromRequest(answers(over))!)}`)

// Controlled account contract, not the live API. `keep` is what the API makes of the answers it's sent, or null to refuse them.
function account(savedInputs: Partial<GeneratePlanRequest>, keep: (sent: GeneratePlanRequest) => GeneratePlanRequest | null = (sent) => sent) {
  let inputs = answers(savedInputs)
  const change = (to: Pick<GeneratePlanRequest, 'level' | 'workouts'>) => {
    inputs = { ...inputs, version: 5, level: to.level, workouts: to.workouts, levelFrom: '2026-10-26', levelFromKm: 24, levelFromLongKm: 8 }
  }
  const seen: { applied: unknown[]; saves: GeneratePlanRequest[]; change: typeof change } = { applied: [], saves: [], change }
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
      change(body)
      return HttpResponse.json(saved())
    }),
    http.get('*/api/v1/me/personal-coach', () => new HttpResponse(null, { status: 404 })),
    http.get('*/api/v1/me/private-coach-pilot', () => new HttpResponse(null, { status: 404 })),
    http.post('*/api/v1/me/plans', async ({ request }) => {
      const sent = (await request.json() as { plan: GeneratePlanRequest }).plan
      seen.saves.push(sent)
      const kept = keep(sent)
      if (!kept) return HttpResponse.json({ detail: 'Use Change my plan to make it easier or harder.', code: 'level_unchanged' }, { status: 409 })
      inputs = kept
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

  it('shows the changed plan when the answer to the change was lost', async () => {
    const seen = account({ version: 5, level: 'Medium' })
    const user = userEvent.setup()
    await findPlanControl('Delete plan')
    // The API saves the change, and the phone never hears about it.
    server.use(http.post('*/api/v1/me/plans/:id/level/apply', () => { seen.change({ level: 'Easy', workouts: null }); return HttpResponse.error() }))
    await user.click(screen.getByRole('button', { name: 'Edit plan' }))
    await user.click(await screen.findByRole('button', { name: 'Change my plan' }))
    await user.click(within(await screen.findByRole('group', { name: 'How hard should your plan be?' })).getByRole('radio', { name: 'Easy' }))
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    await user.click(await screen.findByRole('button', { name: 'Use this plan' }))
    expect(await screen.findByText('Your plan has changed: easy plan from Mon 26 Oct.')).toBeVisible()
    expect(facts().getByText('Easy plan')).toBeVisible()
    expect(screen.queryByText('This plan isn’t saved yet.')).toBeNull()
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

  it('is in words for other answers to the same race, and leads to the saved plan’s own choice', async () => {
    follow({ version: 5, level: 'Hard', goalTime: '00:23:00' })
    const seen = account({ version: 5, level: 'Medium' })
    const user = userEvent.setup()
    expect(await screen.findByText('This plan isn’t saved yet.')).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Edit plan' }))
    expect(await screen.findByText('Medium plan.')).toBeVisible()
    expect(screen.queryByRole('group', { name: 'How hard should your plan be?' })).toBeNull()
    await user.click(screen.getByRole('button', { name: 'Change my plan' }))
    // The new goal isn't saved, so it isn't dropped without a word.
    expect(screen.getByRole('alert')).toHaveTextContent('Your changes here aren’t saved yet. To keep them, choose Build my plan, then Update my plan.')
    await user.click(screen.getByRole('button', { name: 'Leave without saving' }))
    expect(within(await screen.findByRole('group', { name: 'How hard should your plan be?' })).getByRole('radio', { name: 'Medium' })).toBeChecked()
    expect(facts().getByText('Medium plan')).toBeVisible()
    expect(screen.queryByText('This plan isn’t saved yet.')).toBeNull()
    expect(seen.saves).toEqual([])
  })

  it('has a way on when a plan at another level is saved over it', async () => {
    follow({ version: 5, level: 'Hard', goalTime: '00:23:00' })
    const seen = account({ version: 5, level: 'Medium' }, (sent) => sent.level === 'Medium' ? sent : null)
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Update my plan' }))
    await user.click(await screen.findByRole('button', { name: 'Save my other changes' }))
    // The plan that's kept takes the place of the one that isn't.
    await waitFor(() => expect(screen.queryByText('This plan isn’t saved yet.')).toBeNull())
    expect(seen.saves[1]).toMatchObject({ goalTime: '00:23:00', version: 5, level: 'Medium' })
    expect(facts().getByText('Medium plan')).toBeVisible()
    expect(new URLSearchParams(window.location.search).get('lvl')).toBe('medium')
  })

  it('has the same ways on from the plan’s own Save button', async () => {
    follow({ version: 5, level: 'Hard' })
    account({ version: 4 }, (sent) => sent.version === 4 ? sent : null)
    const user = userEvent.setup()
    await user.click(await findPlanControl('Save changes'))
    await user.click(await screen.findByRole('button', { name: 'Open my saved plan' }))
    expect(await screen.findByText(/Your plan was made before you could choose/)).toBeVisible()
    expect(screen.queryByText('This plan isn’t saved yet.')).toBeNull()
  })

  it('shows the plan the account holds after an older link to the same race is saved', async () => {
    follow({ version: 4 })
    account({ version: 5, level: 'Easy' }, (sent) => ({ ...sent, version: 5, level: 'Easy' }))
    const user = userEvent.setup()
    await user.click(await screen.findByRole('button', { name: 'Update my plan' }))
    await waitFor(() => expect(facts().getByText('Easy plan')).toBeVisible())
    expect(screen.queryByText('This plan isn’t saved yet.')).toBeNull()
    expect(new URLSearchParams(window.location.search).get('v')).toBe('5')
  })

  it('forgets where it changed over when the account does, in the link too', async () => {
    account({ version: 5, level: 'Easy', levelFrom: '2026-10-19', levelFromKm: 24, levelFromLongKm: 8 },
      (sent) => ({ ...sent, levelFrom: null, levelFromKm: null, levelFromLongKm: null }))
    const user = userEvent.setup()
    await findPlanControl('Delete plan')
    expect(window.location.search).toContain('lvlfrom')
    await user.click(screen.getByRole('button', { name: 'Edit plan' }))
    await user.type(await screen.findByLabelText(/normal week/), '30')
    await user.click(screen.getByRole('button', { name: 'Build my plan' }))
    await waitFor(() => expect(window.location.search).toContain('now=30'))
    expect(window.location.search).not.toContain('lvlfrom')
    expect(await findPlanControl('Delete plan')).toBeInTheDocument()
    expect(screen.queryByText('This plan isn’t saved yet.')).toBeNull()
  })

  it('isn’t shown for a plan from before levels', async () => {
    account({ version: 4 })
    await findPlanControl('Delete plan')
    expect(facts().queryByText(/(Easy|Medium|Hard) plan/)).toBeNull()
  })

  it('is neither shown nor offered on a plan a coach sets', async () => {
    const levels = { get: vi.fn().mockResolvedValue(mediumPlan), preview: vi.fn(), apply: vi.fn(), reload: vi.fn() }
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
