import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import type { PrivateTrainingOutlook } from '../../lib/types'
import { TrainingOutlookBanner } from './TrainingOutlookBanner'

const outlook = (overrides: Partial<PrivateTrainingOutlook> = {}): PrivateTrainingOutlook => ({
  status: 'Estimate', goalVerdict: 'AtRisk', goalSeconds: 3600,
  lowerSeconds: 3900, upperSeconds: 4200, centralSeconds: 4050,
  confidence: 'Low', evidenceCount: 1, latestResultDate: '2030-04-18',
  summary: 'A recent timed result supports a cautious range.',
  reasons: ['One timed result gives limited evidence.'], ...overrides,
})

describe('the private training outlook', () => {
  it('keeps the ambition separate from the training target and scoped to the plan', async () => {
    const user = userEvent.setup()
    const view = render(<TrainingOutlookBanner key="first" planId="first" outlook={outlook()} />)
    await user.click(screen.getByText('Set race goal'))
    await user.type(screen.getByLabelText(/Finish under/), '3:45:00')
    await user.click(screen.getByText('Save race goal'))
    expect(screen.getByText('Sub 3:45:00')).toBeVisible()
    expect(screen.getByText('1:00:00')).toBeVisible()
    view.rerender(<TrainingOutlookBanner key="second" planId="second" outlook={outlook()} />)
    expect(screen.queryByText('Sub 3:45:00')).toBeNull()
    localStorage.removeItem('taperday:race-aim:first')
  })

  it('keeps the current estimated range distinct from the chosen goal and its verdict', () => {
    render(<TrainingOutlookBanner outlook={outlook()} />)

    const banner = screen.getByRole('region', { name: 'Your training outlook' })
    expect(within(banner).getByText('Current estimate')).toBeInTheDocument()
    expect(within(banner).getByText('Planning range 1:05:00–1:10:00')).toBeInTheDocument()
    expect(within(banner).getByText('1:00:00').parentElement).toHaveTextContent('Goal 1:00:00')
    expect(within(banner).getByText('Goal is at risk')).toBeInTheDocument()
    expect(within(banner).getByText('About 1:07:30')).toBeInTheDocument()
    expect(within(banner).getByText(/Low confidence · 1 timed result/)).toHaveTextContent('Latest result 18 Apr 2030')
  })

  it('opens the actual evidence without adding another main action', async () => {
    const user = userEvent.setup()
    const { container } = render(<TrainingOutlookBanner outlook={outlook()} />)

    expect(container.querySelector('details')).not.toHaveAttribute('open')
    await user.click(screen.getByText('Why this outlook'))
    expect(container.querySelector('details')).toHaveAttribute('open')
    expect(screen.getByText('A recent timed result supports a cautious range.')).toBeVisible()
    expect(screen.getByText('One timed result gives limited evidence.')).toBeVisible()
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
  })

  it('asks for timed evidence instead of deriving a prediction from the goal', () => {
    render(<TrainingOutlookBanner outlook={outlook({ status: 'InsufficientEvidence', goalVerdict: 'NotAssessed', lowerSeconds: null, upperSeconds: null, centralSeconds: null, confidence: 'Unknown', evidenceCount: 0, latestResultDate: null })} />)

    expect(screen.getByText('No current race-time estimate yet')).toBeInTheDocument()
    expect(screen.getByText('Not enough timed evidence for an estimate')).toBeInTheDocument()
    expect(screen.getByText('1:00:00').parentElement).toHaveTextContent('Goal 1:00:00')
    expect(screen.queryByText('Current estimate')).not.toBeInTheDocument()
    expect(screen.queryByText('Goal is at risk')).not.toBeInTheDocument()
    expect(screen.queryByText(/confidence/i)).not.toBeInTheDocument()
  })

  it.each([
    { centralSeconds: null }, { centralSeconds: 4500 }, { lowerSeconds: null }, { upperSeconds: null }, { lowerSeconds: 4300 },
    { lowerSeconds: Number.NaN }, { upperSeconds: Number.POSITIVE_INFINITY }, { evidenceCount: 0 },
  ])('does not present an incomplete or invalid range as an estimate (%j)', invalid => {
    render(<TrainingOutlookBanner outlook={outlook(invalid)} />)

    expect(screen.getByText('No current race-time estimate yet')).toBeInTheDocument()
    expect(screen.queryByText('Current estimate')).not.toBeInTheDocument()
  })

  it('labels unknown confidence and omits an unavailable result date', () => {
    render(<TrainingOutlookBanner outlook={outlook({ confidence: 'Unknown', evidenceCount: 2, latestResultDate: '2030-02-31' })} />)

    expect(screen.getByText('Confidence unknown · 2 timed results')).toBeInTheDocument()
    expect(screen.queryByText(/Latest result/)).not.toBeInTheDocument()
  })
})
