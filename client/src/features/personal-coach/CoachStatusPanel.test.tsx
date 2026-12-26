import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import type { CoachStatus } from '../../lib/types'
import { CoachStatusPanel } from './CoachStatusPanel'

// A made-up configuration: names and yes/no only.
const status = (overrides: Partial<CoachStatus> = {}): CoachStatus => ({
  coachOn: true, weeklyEngineOn: true, garminConfigured: true, aiConfigured: true, aiModel: 'synthetic-model', pilotOn: true,
  assistantConsent: true, privatePlan: true, lastReviewWeek: '2027-01-04', lastReviewAt: '2027-01-10T19:00:00Z',
  lastOutcome: 'provider_used', lastAiReviewWeek: '2027-01-04', aiWillRun: true, ...overrides,
})

const auth = { ...accountsOff, enabled: true, sessionReady: true, getToken: async () => 'synthetic-owner' }
const view = () => render(<AuthContext.Provider value={auth}><CoachStatusPanel /></AuthContext.Provider>)

afterEach(() => vi.restoreAllMocks())

describe('Coach status', () => {
  it('shows what is on, how the last review went, and runs live checks without exposing secrets', async () => {
    vi.spyOn(api.me, 'coachStatus').mockResolvedValue(status())
    const check = vi.spyOn(api.me, 'checkCoach').mockImplementation(async (_token, which) =>
      which === 'ai' ? { check: 'ai', outcome: 'ok', at: '2027-01-11T08:00:00Z' } : { check: 'garmin', outcome: 'ok', at: '2027-01-11T08:00:00Z', runs: 5 })
    const user = userEvent.setup()
    view()

    await user.click(await screen.findByText('Coach status · AI on'))
    expect(screen.getByText(/AI provider \(synthetic-model\)/)).toBeTruthy()
    expect(screen.getByText(/The AI designed the week, checked by the training rules/)).toBeTruthy()
    expect(screen.getByText('The AI will design your next weekly review, checked by the training rules.')).toBeTruthy()

    await user.click(screen.getByRole('button', { name: 'Check AI now' }))
    expect((await screen.findByText(/^AI \(synthetic-model\): Working/)).textContent).toBe('AI (synthetic-model): Working.')
    await user.click(screen.getByRole('button', { name: 'Check Garmin now' }))
    expect((await screen.findByText(/^Garmin:/)).textContent).toBe('Garmin: Working, 5 runs in the last week.')
    expect(check).toHaveBeenCalledTimes(2)
  })

  it('says plainly when the AI won’t run and why a check failed', async () => {
    vi.spyOn(api.me, 'coachStatus').mockResolvedValue(status({ aiConfigured: false, aiModel: null, aiWillRun: false, lastOutcome: 'rules_only', lastAiReviewWeek: null }))
    vi.spyOn(api.me, 'checkCoach').mockResolvedValue({ check: 'ai', outcome: 'not_configured', at: '2027-01-11T08:00:00Z' })
    const user = userEvent.setup()
    view()
    await user.click(await screen.findByText('Coach status'))
    expect(screen.getByText('The next weekly review uses the training rules only.')).toBeTruthy()
    await user.click(screen.getByRole('button', { name: 'Check AI now' }))
    expect((await screen.findByText(/^AI:/)).textContent).toBe('AI: Not configured.')
  })

  it('names the provider and says when a Gemini key’s project is billed instead of free', async () => {
    vi.spyOn(api.me, 'coachStatus').mockResolvedValue(status({ aiModel: 'Gemini, gemini-3.5-flash-lite' }))
    vi.spyOn(api.me, 'checkCoach').mockResolvedValue({ check: 'ai', outcome: 'payment_required', at: '2027-01-11T08:00:00Z' })
    const user = userEvent.setup()
    view()
    await user.click(await screen.findByText('Coach status · AI on'))
    expect(screen.getByText(/AI provider \(Gemini, gemini-3.5-flash-lite\)/)).toBeTruthy()
    await user.click(screen.getByRole('button', { name: 'Check AI now' }))
    const result = (await screen.findByText(/^AI \(Gemini\):/)).textContent
    expect(result).toContain('needs payment')
    expect(result).not.toContain('OpenAI')
  })

  it('tells an empty OpenAI account and a Garmin outage apart from a refused key', async () => {
    vi.spyOn(api.me, 'coachStatus').mockResolvedValue(status())
    vi.spyOn(api.me, 'checkCoach').mockImplementation(async (_token, which) =>
      ({ check: which, outcome: which === 'ai' ? 'no_credit' : 'outage', at: '2027-01-11T08:00:00Z' }))
    const user = userEvent.setup()
    view()
    await user.click(await screen.findByText('Coach status · AI on'))
    await user.click(screen.getByRole('button', { name: 'Check AI now' }))
    expect((await screen.findByText(/^AI \(synthetic-model\):/)).textContent).toBe('AI (synthetic-model): The AI account has no credit left. Add credit with the provider, or use a free provider.')
    await user.click(screen.getByRole('button', { name: 'Check Garmin now' }))
    expect((await screen.findByText(/^Garmin:/)).textContent).toBe('Garmin: The provider didn’t respond (an outage on their side). Try again later.')
  })

  it('shows nothing to anyone but the coach’s owner', async () => {
    const read = vi.spyOn(api.me, 'coachStatus').mockRejectedValue(new ApiError('Not found', 404))
    const { container } = view()
    await vi.waitFor(() => expect(read).toHaveBeenCalled())
    expect(container.textContent).toBe('')
  })
})
