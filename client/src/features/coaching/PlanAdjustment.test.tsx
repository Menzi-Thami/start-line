import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { expect, it, vi } from 'vitest'
import type { CoachingProposal } from '../../lib/types'
import { planFixture } from '../../test/server'
import { PlanAdjustment } from './PlanAdjustment'

const proposal = { token: 'A'.repeat(64), hasChanges: true, canApply: true, proposed: { plan: planFixture, coaching: [] } } as unknown as CoachingProposal
it('previews only on request and applies only after the runner reviews it', async () => {
  const actions = { review: vi.fn().mockResolvedValue(proposal), apply: vi.fn().mockResolvedValue(undefined) }
  const user = userEvent.setup()
  render(<PlanAdjustment current={planFixture} units="km" actions={actions} />)
  expect(actions.review).not.toHaveBeenCalled()
  expect(actions.apply).not.toHaveBeenCalled()
  await user.click(screen.getByRole('button', { name: 'Review my week' }))
  expect(await screen.findByText('This is a preview. Your plan has not changed.')).toBeVisible()
  expect(actions.apply).not.toHaveBeenCalled()
  await user.click(screen.getByRole('button', { name: 'Apply this adjustment' }))
  expect(actions.apply).toHaveBeenCalledExactlyOnceWith(proposal.token, 'NotReported')
})
it('requires a fresh review after a stale proposal is rejected', async () => {
  const actions = { review: vi.fn().mockResolvedValue(proposal), apply: vi.fn().mockRejectedValue(new Error('Review the latest suggestion.')) }
  const user = userEvent.setup()
  render(<PlanAdjustment current={planFixture} units="km" actions={actions} />)
  await user.click(screen.getByRole('button', { name: 'Review my week' }))
  await user.click(await screen.findByRole('button', { name: 'Apply this adjustment' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Review the latest suggestion.')
  expect(screen.queryByRole('button', { name: 'Apply this adjustment' })).toBeNull()
})

it('shows changed pace targets before allowing the adjustment to be applied', async () => {
  const changed = { ...proposal, proposed: { ...proposal.proposed, plan: { ...planFixture, paces: planFixture.paces.map((p) => p.zone === 'Easy' ? { ...p, fastestSecondsPerKm: p.fastestSecondsPerKm + 10, slowestSecondsPerKm: p.slowestSecondsPerKm + 10 } : p) } } }
  const actions = { review: vi.fn().mockResolvedValue(changed), apply: vi.fn() }
  const user = userEvent.setup()
  render(<PlanAdjustment current={planFixture} units="km" actions={actions} />)
  await user.click(screen.getByRole('button', { name: 'Review my week' }))
  expect(await screen.findByText('Pace changes')).toBeVisible()
  expect(screen.getByText(/Easy pace:/)).toHaveTextContent('→')
  expect(actions.apply).not.toHaveBeenCalled()
})

it('invalidates the weekly preview when the recovery answer changes', async () => {
  const actions = { review: vi.fn().mockResolvedValue(proposal), apply: vi.fn() }
  const user = userEvent.setup()
  render(<PlanAdjustment current={planFixture} units="km" actions={actions} />)
  await user.selectOptions(screen.getByLabelText('How recovered do you feel for the week ahead?'), 'Tired')
  await user.click(screen.getByRole('button', { name: 'Review my week' }))
  expect(actions.review).toHaveBeenCalledExactlyOnceWith('Tired')
  expect(await screen.findByRole('button', { name: 'Apply this adjustment' })).toBeVisible()
  await user.selectOptions(screen.getByLabelText('How recovered do you feel for the week ahead?'), 'Ready')
  expect(screen.queryByRole('button', { name: 'Apply this adjustment' })).toBeNull()
  expect(actions.apply).not.toHaveBeenCalled()
})
it('declines a reviewed change without applying it and says the plan stays as it is', async () => {
  const actions = { review: vi.fn().mockResolvedValue(proposal), apply: vi.fn(), decline: vi.fn().mockResolvedValue(undefined) }
  const user = userEvent.setup()
  render(<PlanAdjustment current={planFixture} units="km" actions={actions} />)
  await user.click(screen.getByRole('button', { name: 'Review my week' }))
  await user.click(await screen.findByRole('button', { name: 'Decline this change' }))
  expect(actions.decline).toHaveBeenCalledExactlyOnceWith(proposal.token, 'NotReported')
  expect(actions.apply).not.toHaveBeenCalled()
  expect(await screen.findByRole('status')).toHaveTextContent('Your plan stays as it is')
})

it('requests optional guidance only on explicit action and never applies it', async () => {
  const focus = vi.fn().mockResolvedValue({ assisted: true, tip: 'Stay consistent.' })
  const actions = { focus, review: vi.fn(), apply: vi.fn() }
  render(<PlanAdjustment current={planFixture} units="km" actions={actions} initial={{ ...proposal, aiTips: true }} />)
  const user = userEvent.setup()
  await user.click(screen.getByText('What should I focus on?'))
  expect(focus).not.toHaveBeenCalled()
  await user.click(screen.getByRole('button', { name: 'Get an AI tip' }))
  expect(focus).toHaveBeenCalledExactlyOnceWith(proposal.token, 'NotReported')
  expect(await screen.findByRole('status')).toHaveTextContent('Stay consistent.')
  expect(actions.apply).not.toHaveBeenCalled()
})

it('makes the plan upgrade explicit and lets the runner keep the current plan', async () => {
  const actions = { review: vi.fn().mockResolvedValue({ ...proposal, upgradeFrom: 2 }), apply: vi.fn(), decline: vi.fn() }
  const user = userEvent.setup()
  render(<PlanAdjustment current={planFixture} units="km" actions={actions} />)
  await user.click(screen.getByRole('button', { name: 'Review my week' }))
  expect(await screen.findByRole('button', { name: 'Apply plan update' })).toBeEnabled()
  await user.click(screen.getByRole('button', { name: 'Keep my current plan' }))
  expect(actions.decline).toHaveBeenCalledWith(proposal.token, 'NotReported')
  expect(actions.apply).not.toHaveBeenCalled()
})

it('spells out the race-pace blocks of an updated plan, in the runner’s units', async () => {
  const weeks = planFixture.weeks.map((week, i) => (i === 1 ? { ...week, sessions: [{ ...week.sessions[0]!, type: 'LongRunRacePace' as const,
    title: 'Long run with goal-pace blocks', detail: '4.5 km easy, then 3 × 4 km at goal pace with 1 km easy after each.', distanceKm: 24 }] } : week))
  const update = { ...proposal, hasChanges: true, upgradeFrom: 3, review: undefined, proposed: { ...proposal.proposed, plan: { ...planFixture, weeks } } }
  const { rerender } = render(<PlanAdjustment current={planFixture} units="km" actions={{ review: vi.fn(), apply: vi.fn() }} initial={update} />)
  expect(screen.getByText(/3 × 4 km at goal pace/)).toBeInTheDocument()
  rerender(<PlanAdjustment current={planFixture} units="mi" actions={{ review: vi.fn(), apply: vi.fn() }} initial={update} />)
  expect(screen.getByText(/3 × 2\.5 mi at goal pace/)).toBeInTheDocument()
})

const week = {
  reviewedWeek: '2026-11-02', targetWeek: '2026-11-09', runsPlanned: 5, runsCompleted: 5,
  skipped: 0, missingCheckIns: 0, substitutions: 0, plannedKm: 45, reportedKm: 0, unknownDistances: 5,
  recovery: 'Ready' as const, recoveryFromCheckIn: false,
}

function showReview(review: NonNullable<CoachingProposal['review']>, units: 'km' | 'mi' = 'km') {
  render(<PlanAdjustment current={planFixture} units={units} actions={{ review: vi.fn(), apply: vi.fn() }} initial={{ ...proposal, review }} />)
}

it('credits check-ins without presenting unreported mileage as zero or as the planned total', () => {
  showReview(week)
  expect(screen.getByText('5 of 5 planned runs logged')).toBeVisible()
  expect(screen.getByText('45 km planned')).toBeVisible()
  expect(screen.getByText(/Your check-ins count even without distances/)).toBeVisible()
  expect(screen.queryByText(/km reported/)).not.toBeInTheDocument()
})

it('distinguishes partial distance from missed sessions and substitutions', () => {
  showReview({ ...week, reportedKm: 18, unknownDistances: 1, runsCompleted: 3, skipped: 1, missingCheckIns: 1, substitutions: 1 })
  expect(screen.getByText('3 of 5 planned runs logged · 1 skipped · 1 without a log · 1 substitution')).toBeVisible()
  expect(screen.getByText('45 km planned · 18 km reported so far')).toBeVisible()
  expect(screen.getByText('The reported distance excludes 1 run logged without a distance.')).toBeVisible()
})

it('shows both totals in miles when all distances are available', () => {
  showReview({ ...week, reportedKm: 42, unknownDistances: 0 }, 'mi')
  expect(screen.getByText('28 mi planned · 26.1 mi reported')).toBeVisible()
  expect(screen.queryByText(/excludes|actual weekly distance is unknown/)).not.toBeInTheDocument()
})
