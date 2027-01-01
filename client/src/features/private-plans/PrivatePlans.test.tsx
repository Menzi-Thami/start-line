import { act, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import { clearSnapshot, readSnapshot, saveSnapshot } from '../../lib/home-snapshot'
import { planFixture } from '../../test/server'
import { PrivateImport } from './PrivateImport'
import { PrivateGym } from './PrivateGym'
import { PlanView } from '../plan/PlanView'

const auth = { ...accountsOff, enabled: true, sessionReady: true, account: { id: 'synthetic-owner', name: 'Synthetic runner', email: null }, getToken: async () => 'synthetic-token' }
const wrapper = ({ children }: { children: React.ReactNode }) => <AuthContext.Provider value={auth}>{children}</AuthContext.Provider>
afterEach(() => { vi.restoreAllMocks(); clearSnapshot() })

it('hides import for an account without server entitlement', async () => {
  const access = vi.spyOn(api.me, 'privateAccess').mockResolvedValue({ enabled: false })
  render(<PrivateImport />, { wrapper })
  await waitFor(() => expect(access).toHaveBeenCalled())
  expect(screen.queryByText('Private prescription')).not.toBeInTheDocument()
})

it('requires a reviewed preview and consent; a failed activation retains the preview for recovery', async () => {
  vi.spyOn(api.me, 'privateAccess').mockResolvedValue({ enabled: true })
  const preview = vi.spyOn(api.me, 'previewPrivateImport').mockResolvedValue({ importId: 'synthetic-import', token: 'A'.repeat(64), expiresAt: '2026-10-08T09:30:00Z', replacesCurrent: true, plan: { ...planFixture, isPrivate: true } })
  const activate = vi.spyOn(api.me, 'activatePrivateImport').mockRejectedValue(new Error('Your plan changed. Preview again.'))
  render(<PrivateImport />, { wrapper })
  await userEvent.click(await screen.findByText('Private prescription', { exact: true }))
  const file = new File(['{}'], 'synthetic.json', { type: 'application/json' })
  Object.defineProperty(file, 'text', { value: async () => '{}' })
  await userEvent.upload(screen.getByLabelText(/Choose prescription file|Choose a different file/), file)
  const approve = await screen.findByRole('button', { name: 'Make prescription current' })
  expect(approve).toBeDisabled()
  expect(activate).not.toHaveBeenCalled()
  await userEvent.click(screen.getByRole('checkbox'))
  await userEvent.click(approve)
  expect(await screen.findByRole('status')).toHaveTextContent('Your plan changed. Preview again.')
  expect(screen.getByRole('region', { name: 'Private prescription preview' })).toBeVisible()
  expect(preview).toHaveBeenCalledWith('synthetic-token', {})
})

it('shows paces worth checking without blocking the import', async () => {
  vi.spyOn(api.me, 'privateAccess').mockResolvedValue({ enabled: true })
  const found = { importId: 'synthetic-import', token: 'A'.repeat(64), expiresAt: '2026-10-08T09:30:00Z', replacesCurrent: false, plan: { ...planFixture, isPrivate: true } }
  vi.spyOn(api.me, 'previewPrivateImport').mockResolvedValueOnce({ ...found, warnings: ['Synthetic pace warning.'] }).mockResolvedValueOnce({ ...found, warnings: [] })
  render(<PrivateImport />, { wrapper })
  await userEvent.click(await screen.findByText('Private prescription', { exact: true }))
  const file = new File(['{}'], 'synthetic.json', { type: 'application/json' })
  Object.defineProperty(file, 'text', { value: async () => '{}' })
  await userEvent.upload(screen.getByLabelText(/Choose prescription file/), file)
  expect(await screen.findByRole('note', { name: 'Paces to check' })).toHaveTextContent('Synthetic pace warning.')
  await userEvent.click(screen.getByRole('checkbox'))
  expect(screen.getByRole('button', { name: 'Make prescription current' })).toBeEnabled()
  await userEvent.upload(screen.getByLabelText(/Choose a different file/), file)
  await waitFor(() => expect(screen.queryByRole('note')).not.toBeInTheDocument())
  expect(await screen.findByRole('button', { name: 'Make prescription current' })).toBeVisible()
})

it('lets the runner put the plan on their own days, and only accepts the days they have seen', async () => {
  vi.spyOn(api.me, 'privateAccess').mockResolvedValue({ enabled: true })
  const found = { importId: 'first', token: 'A'.repeat(64), expiresAt: '2026-10-08T09:30:00Z', replacesCurrent: false, plan: { ...planFixture, isPrivate: true }, days: { runDays: ['Tuesday', 'Thursday', 'Saturday'] as const, longRunDay: 'Saturday' as const } }
  const moved = { ...found, importId: 'second', days: { runDays: ['Tuesday', 'Thursday', 'Sunday'] as const, longRunDay: 'Sunday' as const } }
  const preview = vi.spyOn(api.me, 'previewPrivateImport').mockResolvedValueOnce(structuredClone(found) as never).mockRejectedValueOnce(new Error('Spread your running days out.')).mockResolvedValueOnce(structuredClone(moved) as never)
  const activate = vi.spyOn(api.me, 'activatePrivateImport').mockResolvedValue({ planId: 'plan', isCurrent: true })
  render(<PrivateImport />, { wrapper })
  await userEvent.click(await screen.findByText('Private prescription', { exact: true }))
  const file = new File(['{}'], 'synthetic.json', { type: 'application/json' })
  Object.defineProperty(file, 'text', { value: async () => '{"name":"Synthetic","chooseDays":true}' })
  await userEvent.upload(screen.getByLabelText(/Choose prescription file/), file)

  expect(await screen.findByRole('radio', { name: 'Saturday' })).toBeChecked()
  expect(screen.queryByRole('button', { name: 'Use these days' })).not.toBeInTheDocument()
  await userEvent.click(screen.getByRole('checkbox', { name: /I reviewed this prescription/ }))
  await userEvent.click(screen.getByRole('checkbox', { name: 'Saturday' }))
  await userEvent.click(screen.getByRole('checkbox', { name: 'Sunday' }))
  expect(screen.getByRole('button', { name: 'Use these days' })).toBeDisabled()
  await userEvent.click(screen.getByRole('radio', { name: 'Sunday' }))
  expect(screen.getByRole('button', { name: 'Make prescription current' })).toBeDisabled()
  expect(screen.getByRole('checkbox', { name: /I reviewed this prescription/ })).not.toBeChecked()

  await userEvent.click(screen.getByRole('button', { name: 'Use these days' }))
  expect(await screen.findByText('Spread your running days out.')).toBeVisible()
  await userEvent.click(screen.getByRole('button', { name: 'Use these days' }))
  await waitFor(() => expect(screen.queryByRole('button', { name: 'Use these days' })).not.toBeInTheDocument())
  expect(screen.getByRole('status')).toHaveTextContent('Your plan now uses your days.')
  expect(screen.getByText('Review every session')).toHaveFocus()
  expect(preview).toHaveBeenLastCalledWith('synthetic-token', { name: 'Synthetic', chooseDays: true, days: { runDays: ['Tuesday', 'Thursday', 'Sunday'], longRunDay: 'Sunday' } })
  await userEvent.click(screen.getByRole('checkbox', { name: /I reviewed this prescription/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Make prescription current' }))
  await waitFor(() => expect(activate).toHaveBeenCalledWith('synthetic-token', 'second', 'A'.repeat(64)))
})

it('gym completion calls only its owner endpoint and does not complete a same-day run', async () => {
  const session = { ...planFixture.weeks[0]!.sessions[0]!, type: 'Strength' as const, prescriptionId: 'gym-id', gym: 'Upper' as const, gymDone: false }
  const save = vi.spyOn(api.me, 'completePrivateGym').mockResolvedValue({ ...planFixture, isPrivate: true })
  const run = vi.spyOn(api.me, 'saveCheckIn')
  const onChanged = vi.fn()
  render(<PrivateGym planId="plan-id" session={session} today={session.date} onChanged={onChanged} />, { wrapper })
  await userEvent.click(screen.getByRole('button', { name: 'Complete gym' }))
  await waitFor(() => expect(onChanged).toHaveBeenCalled())
  expect(save).toHaveBeenCalledWith('synthetic-token', 'plan-id', 'gym-id', true)
  expect(run).not.toHaveBeenCalled()
})

it('never persists a private current plan or prescription in the home snapshot', () => {
  saveSnapshot('owner', { current: { id: 'plan', name: 'Private name', isPrivate: true, inputs: { raceName: 'Private race' } as never }, plan: { id: 'plan', plan: { ...planFixture, isPrivate: true } } })
  expect(readSnapshot('owner')?.plan).toBeUndefined()
  expect(readSnapshot('owner')?.current).toBeUndefined()
  expect(JSON.stringify(localStorage)).not.toContain('Private name')
})

it('private plans have no share link or calendar subscription and keep their export', () => {
  render(<PlanView plan={{ ...planFixture, isPrivate: true }} today="2026-10-08" units="km" shareUrl="https://example.test/forbidden" />)
  expect(screen.queryByRole('button', { name: 'Share link' })).not.toBeInTheDocument()
  expect(screen.queryByRole('link', { name: /Google Calendar/ })).not.toBeInTheDocument()
  expect(screen.getByText('Download a calendar file')).toBeInTheDocument()
})

it('ignores a gym response after its account view has unmounted', async () => {
  let resolve!: (value: typeof planFixture) => void
  vi.spyOn(api.me, 'completePrivateGym').mockReturnValue(new Promise(done => { resolve = done }))
  const onChanged = vi.fn()
  const session = { ...planFixture.weeks[0]!.sessions[0]!, type: 'Strength' as const, prescriptionId: 'gym-id', gym: 'Upper' as const }
  const view = render(<PrivateGym planId="plan-id" session={session} today={session.date} onChanged={onChanged} />, { wrapper })
  await userEvent.click(screen.getByRole('button', { name: 'Complete gym' }))
  view.unmount()
  await act(async () => resolve({ ...planFixture, isPrivate: true }))
  expect(onChanged).not.toHaveBeenCalled()
})
