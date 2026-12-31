import { act, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import { privateCoachFixture } from '../../test/private-coach-fixture'
import { PrivateCoachPilotPanel } from './PrivateCoachPilotPanel'

const auth = { ...accountsOff, enabled: true, sessionReady: true,
  account: { id: 'synthetic-pilot-owner', name: 'Synthetic runner', email: null },
  getToken: async () => 'synthetic-token',
}
afterEach(() => vi.restoreAllMocks())

async function open(today = '2026-10-18', data = privateCoachFixture()) {
  const user = userEvent.setup()
  vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValue(data)
  render(<AuthContext.Provider value={auth}><PrivateCoachPilotPanel planId={data.planId} today={today} units="km" controls /></AuthContext.Provider>)
  await screen.findByRole('region', { name: 'Your training outlook' })
  await user.click(screen.getByText('Private coach controls'))
  return { user, data }
}

it('keeps reviews suggestion-only even with legacy automatic consent and saves assistant access independently', async () => {
  const legacy = privateCoachFixture()
  legacy.consent.autoEase = true
  const save = vi.spyOn(api.me.privateCoachPilot, 'consent')
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply')
  const { user, data } = await open('2026-10-18', legacy)
  const access = screen.getByRole('checkbox', { name: /Allow assistant access/ })
  expect(screen.queryByRole('checkbox', { name: /Allow bounded weekly/ })).not.toBeInTheDocument()
  expect(screen.getByText(/Every change to your paces, sessions or distance needs your acceptance/)).toBeVisible()
  save.mockResolvedValue({ ...data, consent: { assistantAccess: true, autoEase: false } })
  await user.click(access)
  await waitFor(() => expect(access).toBeEnabled())
  expect(access).toBeChecked()
  expect(save).toHaveBeenLastCalledWith('synthetic-token', { assistantAccess: true, autoEase: false }, expect.any(AbortSignal))
  expect(screen.getByRole('status')).toHaveTextContent('Saved. Assistant access is on.')
  save.mockResolvedValue({ ...data, consent: { assistantAccess: false, autoEase: false } })
  await user.click(access)
  await waitFor(() => expect(access).toBeEnabled())
  expect(access).not.toBeChecked()
  expect(save).toHaveBeenLastCalledWith('synthetic-token', { assistantAccess: false, autoEase: false }, expect.any(AbortSignal))
  expect(apply).not.toHaveBeenCalled()
})

it('offers only current or next week and future quality sessions within the two-week horizon', async () => {
  const { user } = await open()
  await user.click(screen.getByText('Review a plan change'))
  expect(within(screen.getByLabelText('Week')).getAllByRole('option')).toHaveLength(1)
  expect(screen.getByLabelText('Week')).toHaveValue('2026-10-19')
  await user.selectOptions(screen.getByLabelText('Change'), 'EaseSession')
  const choices = within(screen.getByLabelText('Session')).getAllByRole('option').map(option => option.getAttribute('value'))
  expect(choices).toContain('synthetic-2026-10-20')
  expect(choices).not.toContain('synthetic-2026-10-24')
  expect(choices).not.toContain('synthetic-2026-10-18')
  expect(choices).not.toContain('synthetic-2026-11-01')
  expect(choices).not.toContain('synthetic-2026-10-19')
})

it('keeps the exact reviewed token after a transient failed apply so a retry is idempotent', async () => {
  const { user, data } = await open()
  const proposed = { ...data.plan, weeks: data.plan.weeks.map(week => ({ ...week,
    sessions: week.sessions.map(session => session.date === '2026-10-20' ? { ...session, distanceKm: 5.5, detail: 'An easier session.' } : session),
  })) }
  vi.spyOn(api.me.privateCoachPilot, 'preview').mockResolvedValue({ token: 'synthetic-preview-receipt', expiresAt: '2026-10-18T12:15:00Z', reviewRequired: false, summary: 'Ease one future session.', before: data.plan, proposed, reason: 'Heavy legs after the last session.', fromAssistant: false })
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply').mockRejectedValueOnce(new ApiError('Temporary save failure. Try again.', 503))
    .mockResolvedValueOnce({ applied: true, reviewRequired: false, revisionId: 'synthetic-revision', message: 'Reviewed change saved.', context: { ...data, plan: proposed } })
  await user.click(screen.getByText('Review a plan change'))
  await user.type(screen.getByLabelText('Reason'), 'Heavy legs after the last session.')
  await user.click(screen.getByRole('button', { name: 'Preview change' }))
  await screen.findByRole('region', { name: 'Plan change preview' })
  await user.click(screen.getByRole('button', { name: 'Apply reviewed change' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Temporary save failure')
  expect(screen.getByRole('region', { name: 'Plan change preview' })).toBeVisible()
  await user.click(screen.getByRole('button', { name: 'Apply reviewed change' }))
  await screen.findByText('Reviewed change saved.')
  expect(apply).toHaveBeenCalledTimes(2)
  expect(apply.mock.calls.map(call => call[1])).toEqual(['synthetic-preview-receipt', 'synthetic-preview-receipt'])
  expect(screen.queryByRole('region', { name: 'Plan change preview' })).not.toBeInTheDocument()
})

it('does not offer a change inside the protected taper', async () => {
  const { user } = await open('2026-12-01')
  await user.click(screen.getByText('Review a plan change'))
  expect(screen.getByRole('button', { name: 'Preview change' })).toBeDisabled()
})

it('labels timed evidence as a hard effort with bounded distance inputs', async () => {
  const { user } = await open()
  await user.click(screen.getByText('Timed races and benchmarks (1)'))
  expect(screen.getByLabelText('Hard effort (8–10)')).toHaveAttribute('min', '8')
  expect(screen.getByLabelText('Distance (km)')).toHaveAttribute('min', '1')
  expect(screen.getByLabelText('Distance (km)')).toHaveAttribute('max', '60')
})

it('shows dated audited reasons and distinguishes automatic, assistant and owner changes', async () => {
  const data = privateCoachFixture()
  data.revisions = [
    { id: 'synthetic-auto', at: '2026-10-18T07:00:00Z', kind: 'EaseWeek', reason: 'Two recent sessions felt harder than planned.', assistant: false, automatic: true, undoes: null, dates: ['2026-10-20'] },
    { id: 'synthetic-assistant', at: '2026-10-17T07:00:00Z', kind: 'EaseSession', reason: 'Reviewed an easier session.', assistant: true, undoes: null, dates: ['2026-10-22'] },
    { id: 'synthetic-owner', at: '2026-10-16T07:00:00Z', kind: 'Undo', reason: 'Restored the reviewed session.', assistant: false, undoes: 'synthetic-assistant', dates: ['2026-10-22'] },
  ]
  const { user } = await open('2026-10-18', data)
  await user.click(screen.getByText('Coach change history (3)'))
  expect(screen.getByText(/Automatic review/)).toBeVisible()
  expect(screen.getByText(/· Assistant/)).toBeVisible()
  expect(screen.getByText(/· You · Undo/)).toBeVisible()
  expect(screen.getByText('Two recent sessions felt harder than planned.')).toBeVisible()
  expect(screen.getByRole('button', { name: 'Undo latest coach change' })).toBeVisible()
})

it('holds the requested permission visibly while saving and rolls back when that save fails', async () => {
  let reject!: (reason: Error) => void
  const save = vi.spyOn(api.me.privateCoachPilot, 'consent').mockReturnValueOnce(new Promise((_, fail) => { reject = fail }))
  const { user, data } = await open()
  const access = screen.getByRole('checkbox', { name: /Allow assistant access/ })
  await user.click(access)
  expect(access).toBeChecked()
  expect(access).toBeDisabled()
  await act(async () => reject(new ApiError('Permission could not be saved.', 503)))
  expect(await screen.findByRole('alert')).toHaveTextContent('Permission could not be saved.')
  expect(access).not.toBeChecked()
  expect(access).toBeEnabled()
  expect(screen.queryByRole('checkbox', { name: /Allow bounded weekly/ })).not.toBeInTheDocument()
  save.mockResolvedValueOnce({ ...data, consent: { assistantAccess: true, autoEase: false } })
  await user.click(access)
  await waitFor(() => expect(access).toBeEnabled())
  expect(access).toBeChecked()
})

it('opens the evidence form from the empty outlook and explains why a saved short result is insufficient', async () => {
  const data = privateCoachFixture()
  data.benchmarks = []
  data.outlook = { ...data.outlook, status: 'InsufficientEvidence', evidenceCount: 0, centralSeconds: null,
    lowerSeconds: null, upperSeconds: null, evidenceRequirement: 'Use an elapsed-time result of at least 10 km from the last 42 days, at effort 8–10/10.' }
  const read = vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValue(data)
  const save = vi.spyOn(api.me.privateCoachPilot, 'addBenchmark').mockResolvedValue(data)
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply')
  const user = userEvent.setup()
  render(<AuthContext.Provider value={auth}><PrivateCoachPilotPanel planId={data.planId} today="2026-10-18" units="km" controls /></AuthContext.Provider>)
  await user.click(await screen.findByRole('button', { name: 'Add a timed result' }))
  expect(screen.getByLabelText('Date')).toHaveFocus()
  for (const node of screen.getAllByText(/at least 10 km/)) expect(node).toBeVisible()
  await user.type(screen.getByLabelText('Date'), '2026-10-17')
  await user.type(screen.getByLabelText('Distance (km)'), '5')
  await user.type(screen.getByLabelText('Elapsed time (HH:MM:SS)'), '00:26:00')
  await user.type(screen.getByLabelText('Hard effort (8–10)'), '9')
  await user.click(screen.getByRole('button', { name: 'Save timed result' }))
  expect(await screen.findByText(/Saved. More evidence is needed for an estimate/)).toBeVisible()
  expect(save).toHaveBeenCalledTimes(1)
  expect(read).toHaveBeenCalledTimes(1)
  expect(apply).not.toHaveBeenCalled()
})

it('keeps the measured time visible during a hold and handles an unknown finish', async () => {
  const data = privateCoachFixture()
  data.timeTrial = { plannedOn: '2026-10-16', date: '2026-10-17', distanceKm: 5, elapsedSeconds: 1500,
    estimatedRaceSeconds: null, reach: 'NotAssessed', fasterPacesHeld: true }
  await open('2026-10-18', data)
  const trial = screen.getByRole('region', { name: 'Time trial result' })
  expect(trial).toHaveTextContent('25:00')
  expect(trial).toHaveTextContent('More evidence')
  expect(trial).toHaveTextContent('Your time counts')
  expect(trial).not.toHaveTextContent('Estimated race time')
})

it('reviews evidence-based speed work without writing until the exact preview is accepted', async () => {
  const data = privateCoachFixture()
  data.paceReviewNote = 'Based on a recent hard effort.'
  data.paceReview = { kind: 'CalibratePaces', reason: 'Review', fitnessReview: true, benchmarkId: 'owned', paceShiftSeconds: 6 }
  const proposed = { ...data.plan, paces: data.plan.paces.map(p => p.zone === 'Tempo' ? { ...p, fastestSecondsPerKm: p.fastestSecondsPerKm - 6 } : p) }
  const preview = vi.spyOn(api.me.privateCoachPilot, 'preview').mockResolvedValue({
    token: 'fitness-token', expiresAt: '2026-10-18T12:15:00Z', reviewRequired: true, summary: 'Review', before: data.plan, proposed, reason: 'Review', fromAssistant: false,
  })
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply').mockResolvedValue({
    applied: true, reviewRequired: false, revisionId: 'saved', message: 'Saved', context: { ...data, plan: proposed, paceReview: null },
  })
  const { user } = await open('2026-10-18', data)
  await user.click(screen.getByText('Preview new paces'))
  expect(preview).toHaveBeenCalledWith('synthetic-token', data.paceReview, expect.any(AbortSignal))
  await user.click(await screen.findByText('Keep current paces'))
  expect(apply).not.toHaveBeenCalled()
  await user.click(screen.getByText('Preview new paces'))
  await user.click(await screen.findByText('Apply reviewed paces'))
  expect(apply).toHaveBeenCalledWith('synthetic-token', 'fitness-token', expect.any(AbortSignal))
  await waitFor(() => expect(screen.queryByText('Preview new paces')).not.toBeInTheDocument())
})
