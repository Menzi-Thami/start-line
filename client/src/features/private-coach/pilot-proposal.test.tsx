import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import { privateCoachFixture } from '../../test/private-coach-fixture'
import { capturePilotProposal, pendingPilotProposal } from './pilot-proposal'
import { PrivateCoachPilotPanel } from './PrivateCoachPilotPanel'

const auth = { ...accountsOff, enabled: true, sessionReady: true,
  account: { id: 'synthetic-pilot-owner', name: 'Synthetic runner', email: null },
  getToken: async () => 'synthetic-token',
}
beforeEach(() => { sessionStorage.clear(); window.history.replaceState(null, '', '/?view=home') })
afterEach(() => { vi.restoreAllMocks(); vi.useRealTimers() })

function openLink(proposal = 'synthetic-assistant-proof') {
  window.history.replaceState(null, '', `/?view=home#pilot-proposal=${encodeURIComponent(proposal)}`)
  capturePilotProposal()
}

function show(onPlanChanged = vi.fn()) {
  const data = privateCoachFixture()
  vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValue(data)
  const proposed = { ...data.plan, weeks: data.plan.weeks.map(week => ({ ...week,
    sessions: week.sessions.map(session => session.date === '2026-10-20' ? { ...session, distanceKm: 5.5, detail: 'An easier session.' } : session),
  })) }
  render(<AuthContext.Provider value={auth}><PrivateCoachPilotPanel planId={data.planId} today="2026-10-18" units="km" onPlanChanged={onPlanChanged} /></AuthContext.Provider>)
  return { data, proposed, onPlanChanged }
}

it('takes the proposal out of the address bar and keeps it only for this tab, briefly', () => {
  openLink('proof with/odd+characters')
  expect(window.location.hash).toBe('')
  expect(window.location.search).toBe('?view=home')
  expect(pendingPilotProposal()).toBe('proof with/odd+characters')
  vi.useFakeTimers({ now: Date.now() + 16 * 60 * 1000, toFake: ['Date'] })
  expect(pendingPilotProposal()).toBeNull()
})

it('shows the assistant proposal and changes the plan only when the owner applies it', async () => {
  openLink()
  const user = userEvent.setup()
  const { data, proposed, onPlanChanged } = show()
  const review = vi.spyOn(api.me.privateCoachPilot, 'review').mockResolvedValue({ token: 'synthetic-assistant-proof', expiresAt: '2026-10-18T12:15:00Z',
    reviewRequired: true, summary: 'Ease one future session.', before: data.plan, proposed, reason: 'Two runs felt harder than planned.', fromAssistant: true })
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply').mockResolvedValue({ applied: true, reviewRequired: false, revisionId: 'synthetic-revision',
    message: 'Your private plan was updated in place.', context: { ...data, plan: proposed } })

  const card = await screen.findByRole('region', { name: 'Suggested plan change' })
  await screen.findByText('Two runs felt harder than planned.')
  expect(card).toHaveTextContent('Your assistant suggested this change. Nothing changes until you choose Apply.')
  expect(card).toHaveTextContent('An easier session.')
  expect(review).toHaveBeenCalledWith('synthetic-token', 'synthetic-assistant-proof', expect.any(AbortSignal))
  expect(apply).not.toHaveBeenCalled()

  await user.click(screen.getByRole('button', { name: 'Apply this change' }))
  await screen.findByText('Your private plan was updated in place.')
  expect(apply).toHaveBeenCalledWith('synthetic-token', 'synthetic-assistant-proof', expect.any(AbortSignal))
  expect(onPlanChanged).toHaveBeenCalledWith(proposed)
  expect(screen.queryByRole('region', { name: 'Suggested plan change' })).not.toBeInTheDocument()
  expect(pendingPilotProposal()).toBeNull()
})

it('explains a stale proposal, forgets it and never applies it', async () => {
  openLink()
  const user = userEvent.setup()
  show()
  vi.spyOn(api.me.privateCoachPilot, 'review').mockRejectedValue(new ApiError('Preview again before applying.', 409, {}, 'pilot_preview_changed'))
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply')

  expect(await screen.findByRole('alert')).toHaveTextContent('This suggestion has expired, or your plan has changed since it was made.')
  expect(screen.queryByRole('button', { name: 'Apply this change' })).not.toBeInTheDocument()
  expect(pendingPilotProposal()).toBeNull()
  await user.click(screen.getByRole('button', { name: 'Close' }))
  await waitFor(() => expect(screen.queryByRole('region', { name: 'Suggested plan change' })).not.toBeInTheDocument())
  expect(apply).not.toHaveBeenCalled()
})

it('lets the owner set a proposal aside without applying it', async () => {
  openLink()
  const user = userEvent.setup()
  const { data, proposed } = show()
  vi.spyOn(api.me.privateCoachPilot, 'review').mockResolvedValue({ token: 'synthetic-assistant-proof', expiresAt: '2026-10-18T12:15:00Z',
    reviewRequired: true, summary: 'Ease one future session.', before: data.plan, proposed, reason: 'Two runs felt harder than planned.', fromAssistant: true })
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply')

  await user.click(await screen.findByRole('button', { name: 'Not now' }))
  expect(screen.queryByRole('region', { name: 'Suggested plan change' })).not.toBeInTheDocument()
  expect(pendingPilotProposal()).toBeNull()
  expect(apply).not.toHaveBeenCalled()
})
