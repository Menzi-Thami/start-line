import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { PreparedPlan } from '../../lib/types'
import { planFixture } from '../../test/server'
import { WaitingPlan } from './WaitingPlan'

const auth = { ...accountsOff, enabled: true, sessionReady: true, account: { id: 'synthetic-owner', name: 'Synthetic runner', email: null }, getToken: async () => 'synthetic-token' }
const wrapper = ({ children }: { children: React.ReactNode }) => <AuthContext.Provider value={auth}>{children}</AuthContext.Provider>
const prepared: PreparedPlan = {
  id: 'prepared', greeting: 'Hey Sam, your new plan is waiting for you 😉', accepted: false, weeks: [{ km: 30, raceKm: null }, { km: 42, raceKm: 21.1 }],
  pages: [
    { scene: 'Hello', title: 'This is your plan', lines: ['We made it for you.'] },
    { scene: 'Easy', title: 'Easy runs', lines: ['Run slowly enough to chat.'], facts: [{ label: 'Pace', value: '6:00 to 7:00 per km' }] },
  ],
}
const preview = { importId: 'first', token: 'A'.repeat(64), expiresAt: '2026-10-08T09:30:00Z', replacesCurrent: true, plan: { ...planFixture, isPrivate: true }, days: { runDays: ['Tuesday', 'Thursday', 'Saturday'] as ('Tuesday' | 'Thursday' | 'Saturday')[], longRunDay: 'Saturday' as const } }
const next = () => userEvent.click(screen.getByRole('button', { name: 'Next' }))
afterEach(() => vi.restoreAllMocks())

it('shows nothing when no plan is waiting', async () => {
  const find = vi.spyOn(api.me, 'preparedPlan').mockResolvedValue(undefined)
  const { container } = render(<WaitingPlan />, { wrapper })
  await waitFor(() => expect(find).toHaveBeenCalled())
  expect(container).toBeEmptyDOMElement()
})

it('greets the runner, explains each run, and starts the plan on their days only when they agree', async () => {
  vi.spyOn(api.me, 'preparedPlan').mockResolvedValue(prepared)
  const look = vi.spyOn(api.me, 'previewPreparedPlan').mockResolvedValueOnce(structuredClone(preview))
    .mockRejectedValueOnce(new Error('Spread your running days out.'))
    .mockResolvedValueOnce({ ...structuredClone(preview), importId: 'second', days: { runDays: ['Tuesday', 'Thursday', 'Sunday'], longRunDay: 'Sunday' } })
  const activate = vi.spyOn(api.me, 'activatePrivateImport').mockResolvedValue({ planId: 'plan', isCurrent: true })
  render(<WaitingPlan />, { wrapper })
  expect(await screen.findByText(prepared.greeting)).toBeVisible()
  expect(look).not.toHaveBeenCalled()

  await userEvent.click(screen.getByRole('button', { name: 'Show me' }))
  expect(await screen.findByRole('dialog', { name: 'This is your plan' })).toBeVisible()
  await next()
  expect(screen.getByRole('heading', { name: 'Easy runs' })).toHaveFocus()
  expect(screen.getByText('6:00 to 7:00 per km')).toBeVisible()
  await next()

  expect(screen.getByRole('heading', { name: 'Now pick your days' })).toBeVisible()
  await userEvent.click(screen.getByRole('checkbox', { name: 'Saturday' }))
  expect(screen.getByRole('button', { name: 'Use these days' })).toBeDisabled()
  await userEvent.click(screen.getByRole('checkbox', { name: 'Sunday' }))
  await userEvent.click(screen.getByRole('radio', { name: 'Sunday' }))
  await new Promise(resolve => setTimeout(resolve, 360))
  await userEvent.click(screen.getByRole('button', { name: 'Use these days' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Spread your running days out.')
  await userEvent.click(screen.getByRole('button', { name: 'Use these days' }))

  expect(await screen.findByRole('heading', { name: 'Your first week' })).toBeVisible()
  expect(look).toHaveBeenLastCalledWith('synthetic-token', 'prepared', { runDays: ['Tuesday', 'Thursday', 'Sunday'], longRunDay: 'Sunday' })
  expect(screen.getByRole('button', { name: 'Start my plan' })).toBeDisabled()
  await userEvent.click(screen.getByRole('checkbox', { name: /want to use it/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Start my plan' }))
  expect(await screen.findByRole('heading', { name: 'You’re all set!' })).toBeVisible()
  expect(activate).toHaveBeenCalledWith('synthetic-token', 'second', 'A'.repeat(64))
  await userEvent.click(screen.getByRole('button', { name: 'Let’s go' }))
  expect(screen.queryByText(prepared.greeting)).not.toBeInTheDocument()
})

it('asks again after a plan that did not save, and closing leaves it waiting', async () => {
  vi.spyOn(api.me, 'preparedPlan').mockResolvedValue({ ...prepared, pages: prepared.pages.slice(0, 1) })
  vi.spyOn(api.me, 'previewPreparedPlan').mockResolvedValueOnce({ ...structuredClone(preview), days: null }).mockResolvedValueOnce({ ...structuredClone(preview), importId: 'fresh', days: null })
  const activate = vi.spyOn(api.me, 'activatePrivateImport').mockRejectedValueOnce(new Error('Preview the import again.'))
  render(<WaitingPlan />, { wrapper })
  await userEvent.click(await screen.findByRole('button', { name: 'Show me' }))
  await screen.findByRole('dialog')
  await next()
  await userEvent.click(await screen.findByRole('checkbox', { name: /want to use it/ }))
  await userEvent.click(screen.getByRole('button', { name: 'Start my plan' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Nothing has changed yet')
  expect(screen.getByRole('checkbox', { name: /want to use it/ })).not.toBeChecked()
  expect(activate).toHaveBeenCalledTimes(1)
  await userEvent.keyboard('{Escape}')
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  expect(screen.getByText(prepared.greeting)).toBeVisible()
  expect(screen.getByRole('button', { name: 'Show me' })).toHaveFocus()
})

it('can be watched again from Account after it was accepted, without offering it again', async () => {
  vi.spyOn(api.me, 'preparedPlan').mockResolvedValue({ ...prepared, accepted: true })
  const look = vi.spyOn(api.me, 'previewPreparedPlan')
  render(<WaitingPlan again />, { wrapper })
  await userEvent.click(await screen.findByRole('button', { name: 'Watch how to run your plan' }))
  await screen.findByRole('dialog')
  await next()
  expect(screen.getByRole('button', { name: 'Done' })).toBeVisible()
  expect(look).not.toHaveBeenCalled()
})

it('offers to try again when the plan could not load while the clips were playing', async () => {
  vi.spyOn(api.me, 'preparedPlan').mockResolvedValue(prepared)
  const look = vi.spyOn(api.me, 'previewPreparedPlan').mockRejectedValueOnce(new Error('No connection.')).mockResolvedValueOnce(structuredClone(preview))
  render(<WaitingPlan />, { wrapper })
  await userEvent.click(await screen.findByRole('button', { name: 'Show me' }))
  await screen.findByRole('dialog')
  await waitFor(() => expect(look).toHaveBeenCalledTimes(1))
  await next()
  await next()
  expect(await screen.findByRole('alert')).toHaveTextContent('No connection.')
  await userEvent.click(screen.getByRole('button', { name: 'Try again' }))
  const days = await screen.findByRole('heading', { name: 'Now pick your days' })
  await waitFor(() => expect(days).toHaveFocus())
  // A double tap on Next can't accept days nobody has seen.
  await userEvent.click(screen.getByRole('button', { name: 'Use these days' }))
  expect(days).toBeVisible()
})

it('keeps the pictures, without motion, on every clip after motion was paused', async () => {
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener: () => undefined, removeEventListener: () => undefined }))
  vi.spyOn(api.me, 'preparedPlan').mockResolvedValue({ ...prepared, accepted: true })
  render(<WaitingPlan again />, { wrapper })
  await userEvent.click(await screen.findByRole('button', { name: 'Watch how to run your plan' }))
  await userEvent.click(await screen.findByRole('button', { name: 'Pause animation' }))
  expect(document.querySelector('.walk-clip')).toHaveClass('is-paused')
  await next()
  expect(document.querySelector('.walk-clip')).toHaveClass('is-still')
  await userEvent.click(screen.getByRole('button', { name: 'Play animation' }))
  expect(document.querySelector('.walk-clip')).not.toHaveClass('is-still')
  vi.unstubAllGlobals()
})
