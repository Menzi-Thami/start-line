import { act, fireEvent, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import { accountsOff, AuthContext } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { ActivitySummary, PersonalBest } from '../../lib/types'
import { PaceGuide } from './PaceGuide'
import { guide, parseResult, recentResults } from './pace-guide'

const best: PersonalBest = { activityId: 'run', seconds: 1532, distanceMetres: 5000, localDate: '2026-12-28', source: 'Upload', name: '5K', paceSecondsPerKm: 306.4 }
afterEach(() => vi.restoreAllMocks())

it('uses recent bests only and rejects invalid times', () => {
  expect(recentResults([best], '2027-02-08')).toHaveLength(1)
  expect(recentResults([best], '2027-02-09')).toHaveLength(0)
  expect(recentResults([best], '2026-12-27')).toHaveLength(0)
  expect(parseResult('3:59:00')).toBe(14340)
  expect(parseResult('25:60')).toBe(0)
  expect(guide(5, 0)).toBeNull()
})

it('updates without a submit button and hides old numbers for invalid input', async () => {
  const user = userEvent.setup()
  render(<PaceGuide units="km" today="2026-12-28" revision={0} />)
  await user.click(screen.getByText('Your paces'))
  const time = await screen.findByPlaceholderText('25:32')
  fireEvent.change(time, { target: { value: '25:32' } })
  expect(screen.getByText('6:26–7:06/km')).toBeInTheDocument()
  expect(screen.getByText('53:14')).toBeInTheDocument()
  fireEvent.change(time, { target: { value: '25:65' } })
  expect(screen.queryByText('53:14')).not.toBeInTheDocument()
})

it('loads on demand and drops the previous account’s result immediately', async () => {
  const user = userEvent.setup()
  const get = vi.spyOn(api.me, 'bests').mockResolvedValueOnce([best]).mockResolvedValue([])
  const runs = [{ id: 'run' }] as ActivitySummary[]
  const panel = (id: string) => <AuthContext.Provider value={{ ...accountsOff, enabled: true,
    account: { id, name: id, email: null }, getToken: async () => 'synthetic' }}>
    <PaceGuide units="mi" today="2026-12-28" runs={runs} revision={1} />
  </AuthContext.Provider>
  const { rerender } = render(panel('one'))
  expect(get).not.toHaveBeenCalled()
  await user.click(screen.getByText('Your paces'))
  expect(await screen.findByText('8:13/mi')).toBeInTheDocument()
  rerender(panel('two'))
  expect(screen.queryByText('8:13/mi')).not.toBeInTheDocument()
  await act(async () => { await get.mock.results[1]?.value })
  expect(get).toHaveBeenCalledTimes(2)
  expect(screen.queryByText('8:13/mi')).not.toBeInTheDocument()
})
