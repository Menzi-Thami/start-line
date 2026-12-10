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

it('saves weekly easing independently and preserves it when assistant access is withdrawn', async () => {
  const save = vi.spyOn(api.me.privateCoachPilot, 'consent')
  const { user, data } = await open()
  const access = screen.getByRole('checkbox', { name: /Allow assistant access/ })
  const automatic = screen.getByRole('checkbox', { name: /Allow my coach to ease/ })
  expect(automatic).toBeEnabled()
  save.mockResolvedValue({ ...data, consent: { assistantAccess: false, autoEase: true } })
  await user.click(automatic)
  await waitFor(() => expect(automatic).toBeEnabled())
  expect(automatic).toBeChecked()
  expect(access).not.toBeChecked()
  expect(save).toHaveBeenLastCalledWith('synthetic-token', { assistantAccess: false, autoEase: true, assistantApply: false, autoProgress: false }, expect.any(AbortSignal))
  save.mockResolvedValue({ ...data, consent: { assistantAccess: true, autoEase: true } })
  await user.click(access)
  await waitFor(() => expect(access).toBeEnabled())
  expect(access).toBeChecked()
  // The confirmation sits right under the permissions and names what changed.
  expect(screen.getByRole('status')).toHaveTextContent('Saved. Assistant access is on.')
  expect(access.closest('fieldset')!.nextElementSibling).toBe(screen.getByRole('status'))
  save.mockResolvedValue({ ...data, consent: { assistantAccess: false, autoEase: true } })
  await user.click(access)
  await waitFor(() => expect(access).toBeEnabled())
  expect(access).not.toBeChecked()
  expect(automatic).toBeChecked()
  expect(save).toHaveBeenLastCalledWith('synthetic-token', { assistantAccess: false, autoEase: true, assistantApply: false, autoProgress: false }, expect.any(AbortSignal))
  save.mockResolvedValue(data)
  await user.click(automatic)
  await waitFor(() => expect(automatic).toBeEnabled())
  expect(automatic).not.toBeChecked()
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

it('requires separate assistant-write permission and clears it when assistant access is withdrawn', async () => {
  const save = vi.spyOn(api.me.privateCoachPilot, 'consent')
  const { user, data } = await open()
  const access = screen.getByRole('checkbox', { name: /Allow assistant access/ })
  const writes = screen.getByRole('checkbox', { name: /Allow my assistant to apply/ })
  expect(writes).toBeDisabled()
  expect(writes).not.toBeChecked()
  save.mockResolvedValue({ ...data, consent: { assistantAccess: true, autoEase: false, assistantApply: false } })
  await user.click(access)
  await waitFor(() => expect(writes).toBeEnabled())
  expect(writes).not.toBeChecked()
  save.mockResolvedValue({ ...data, consent: { assistantAccess: true, autoEase: false, assistantApply: true } })
  await user.click(writes)
  await waitFor(() => expect(writes).toBeChecked())
  expect(screen.getByRole('status')).toHaveTextContent('Assistant plan updates are on.')
  save.mockResolvedValue({ ...data, consent: { assistantAccess: false, autoEase: false, assistantApply: false } })
  await user.click(access)
  await waitFor(() => expect(writes).toBeDisabled())
  expect(writes).not.toBeChecked()
  expect(save).toHaveBeenLastCalledWith('synthetic-token', { assistantAccess: false, autoEase: false, assistantApply: false, autoProgress: false }, expect.any(AbortSignal))
})

it('lets the private coach progress independently of assistant access and preserves that permission on read revocation', async () => {
  const save = vi.spyOn(api.me.privateCoachPilot, 'consent')
  const { user, data } = await open()
  const progress = screen.getByRole('checkbox', { name: /Allow my coach to progress/ })
  expect(progress).toBeEnabled()
  expect(progress).not.toBeChecked()
  save.mockResolvedValue({ ...data, consent: { assistantAccess: false, autoEase: false, autoProgress: true, assistantApply: false } })
  await user.click(progress)
  await waitFor(() => expect(progress).toBeChecked())
  expect(screen.getByRole('status')).toHaveTextContent('Automatic progression is on.')
  expect(save).toHaveBeenLastCalledWith('synthetic-token', { assistantAccess: false, autoEase: false, assistantApply: false, autoProgress: true }, expect.any(AbortSignal))
  const access = screen.getByRole('checkbox', { name: /Allow assistant access/ })
  save.mockResolvedValue({ ...data, consent: { assistantAccess: true, autoEase: false, autoProgress: true, assistantApply: false } })
  await user.click(access)
  await waitFor(() => expect(access).toBeEnabled())
  save.mockResolvedValue({ ...data, consent: { assistantAccess: false, autoEase: false, autoProgress: true, assistantApply: false } })
  await user.click(access)
  await waitFor(() => expect(access).not.toBeChecked())
  expect(progress).toBeChecked()
})

it('explains Progress, Hold or Ease and distinguishes evidence readiness from automatic permission', async () => {
  const data = privateCoachFixture()
  data.assessment = { verdict: 'Progress', summary: 'Two comparable sessions were on target and comfortable.', sessionDate: '2026-10-20', evidenceCount: 2, automaticAllowed: false }
  await open('2026-10-18', data)
  const assessment = screen.getByRole('region', { name: "Your coach’s assessment" })
  expect(within(assessment).getByRole('heading', { name: 'Ready to progress' })).toBeVisible()
  expect(assessment).toHaveTextContent('Two comparable sessions were on target and comfortable.')
  expect(assessment).toHaveTextContent('Automatic progression is off.')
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
  expect(screen.getByText(/· Automatic review/)).toBeVisible()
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
  expect(screen.getByRole('checkbox', { name: /Allow my coach to ease/ })).toBeEnabled()
  save.mockResolvedValueOnce({ ...data, consent: { assistantAccess: true, autoEase: false } })
  await user.click(access)
  await waitFor(() => expect(access).toBeEnabled())
  expect(access).toBeChecked()
})
