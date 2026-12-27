import { fireEvent, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import type { PlanInputs } from '../../lib/plan-url'
import { racesFixture } from '../../test/server'
import { BuilderForm } from './BuilderForm'

const inputs: PlanInputs = { raceName: 'Local 15K', distanceKm: 15, raceDate: '2027-02-28', goalSeconds: 5400,
  runDays: ['Tuesday', 'Thursday', 'Sunday'], longRunDay: 'Sunday', experience: 'Regular', strengthDays: [], version: 3 }

function show(saved = false) {
  const onSubmit = vi.fn()
  render(<BuilderForm races={{ kind: 'ready', races: racesFixture }} onRetryRaces={vi.fn()} initial={inputs} saved={saved} units="km" busy={false} serverErrors={{}} today="2026-11-09" onSubmit={onSubmit} />)
  return { onSubmit, user: userEvent.setup() }
}

describe('holidays while creating a plan', () => {
  it('asks for both dates, then builds the plan around them', async () => {
    const { onSubmit, user } = show()
    await user.click(screen.getByRole('button', { name: 'Change days' }))
    await user.click(screen.getByRole('button', { name: 'Add a holiday' }))
    await user.click(screen.getByRole('button', { name: 'Continue' }))
    const problem = 'Choose both dates for each holiday, or remove it.'
    expect(screen.getByRole('alert')).toHaveTextContent(problem)
    expect(screen.getAllByText(problem)).toHaveLength(2)
    fireEvent.change(screen.getByLabelText('First day away'), { target: { value: '2026-12-20' } })
    fireEvent.change(screen.getByLabelText('Back to training on'), { target: { value: '2026-12-28' } })
    await user.click(screen.getByRole('button', { name: 'Continue' }))
    expect(screen.getByText('Sun 20 Dec to Sun 27 Dec')).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Build my plan' }))
    expect(onSubmit.mock.calls[0]![0].holidays).toEqual([{ from: '2026-12-20', back: '2026-12-28', activity: 'Rest' }])
  })

  it('leaves a saved plan to Plan a break', async () => {
    const { user } = show(true)
    await user.click(screen.getByRole('button', { name: 'Change days' }))
    expect(screen.queryByRole('button', { name: 'Add a holiday' })).toBeNull()
  })
})
