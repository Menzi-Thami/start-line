import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import type { ReactNode } from 'react'
import { describe, expect, it } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import type { PrivateTrainingOutlook } from '../../lib/types'
import { server } from '../../test/server'
import { TrainingOutlookBanner } from './TrainingOutlookBanner'

const signedIn = { ...accountsOff, enabled: true, getToken: async () => 'token' }
const Signed = ({ children }: { children: ReactNode }) => <AuthContext.Provider value={signedIn}>{children}</AuthContext.Provider>

const outlook = (overrides: Partial<PrivateTrainingOutlook> = {}): PrivateTrainingOutlook => ({
  status: 'Estimate', goalVerdict: 'AtRisk', goalSeconds: 3600,
  lowerSeconds: 3900, upperSeconds: 4200, centralSeconds: 4050,
  confidence: 'Low', evidenceCount: 1, latestResultDate: '2030-04-18',
  summary: 'A recent timed result supports a cautious range.',
  reasons: ['One timed result gives limited evidence.'], ...overrides,
})

describe('the private training outlook', () => {
  it('checks the draft, previews a suggestion and accepts only with its token', async () => {
    const user = userEvent.setup()
    const sent: unknown[] = []
    let applied = false
    server.use(http.post('*/api/v1/me/plans/first/goal/apply', async ({ request }) => {
      sent.push(await request.json())
      return HttpResponse.json({ token: 'review', suggestedGoal: '01:07:30', proposed: {
        goalPaceSecondsPerKm: 405, paces: [], weeks: [{ number: 2, startDate: '2030-04-15', plannedKm: 32, phase: 'Build' }],
      } })
    }))
    render(<Signed><TrainingOutlookBanner planId="first" standard={{ today: '2030-04-18', applied: () => { applied = true } }} outlook={outlook()} /></Signed>)
    await user.click(screen.getByText('Set race goal'))
    expect(screen.getByText(/faster than your estimated range/)).toBeVisible()
    await user.click(screen.getByText(/Use suggested time/))
    expect(screen.getByText(/falls within/)).toBeVisible()
    expect(sent).toHaveLength(0)
    await user.click(screen.getByText('Preview training'))
    await user.click(await screen.findByText('Review remaining weeks'))
    expect(screen.getByText(/Week 2/)).toBeVisible()
    expect(applied).toBe(false)
    await user.click(screen.getByText('Train for this goal'))
    await waitFor(() => expect(applied).toBe(true))
    expect(sent).toEqual([{ chosenAim: '01:07:31' }, { chosenAim: '01:07:31', token: 'review' }])
  })

  it('lets a marathon runner train for the saved aim and refreshes the prescription', async () => {
    const user = userEvent.setup()
    let refreshed = false
    let sent: unknown
    server.use(http.put('*/api/v1/me/plans/first/race-aim', async ({ request }) => {
      sent = await request.json()
      return HttpResponse.json({ aim: '03:40:00' })
    }))
    render(<Signed><TrainingOutlookBanner planId="first" marathon raceAim="03:40:00" outlook={outlook({ goalSeconds: 14340 })}
      onTrain={async () => { refreshed = true }} /></Signed>)
    await user.click(screen.getByText('Edit race goal'))
    expect(screen.getByText(/5:12–5:17/)).toBeVisible()
    await user.click(screen.getByText('Train for this goal'))
    await waitFor(() => expect(refreshed).toBe(true))
    expect(sent).toEqual({ aim: '03:40:00', trainFrom: '03:59:00' })
  })

  it('saves the ambition with the plan, separate from the training target', async () => {
    const user = userEvent.setup()
    const sent: unknown[] = []
    server.use(http.put('*/api/v1/me/plans/first/race-aim', async ({ request }) => {
      const body = await request.json() as { aim: string | null }
      sent.push(body)
      return HttpResponse.json(body)
    }))
    render(<Signed><TrainingOutlookBanner planId="first" outlook={outlook()} /></Signed>)
    await user.click(screen.getByText('Set race goal'))
    await user.selectOptions(screen.getByLabelText('Hours'), '3')
    await user.selectOptions(screen.getByLabelText('Minutes'), '45')
    await user.click(screen.getByText('Save race goal'))
    expect(await screen.findByText('Sub 3:45:00')).toBeVisible()
    expect(sent).toEqual([{ aim: '03:45:00' }])
    expect(screen.getByText('1:00:00')).toBeVisible()
  })

  it.each([
    ['1:04:59', 'beyond your current form'],
    ['1:05:00', 'a stretch right now'],
    ['1:07:30', 'on track'],
    ['1:10:01', 'you’re already quicker than this'],
  ])('updates the verdict immediately after saving %s', async (value, expected) => {
    server.use(http.put('*/api/v1/me/plans/first/race-aim', () => HttpResponse.json({ aim: '0' + value })))
    const user = userEvent.setup()
    render(<Signed><TrainingOutlookBanner planId="first" outlook={outlook()} /></Signed>)
    await user.click(screen.getByText('Set race goal'))
    const [, minutes, seconds] = value.split(':')
    await user.selectOptions(screen.getByLabelText('Minutes'), String(Number(minutes)))
    await user.selectOptions(screen.getByLabelText('Seconds'), String(Number(seconds)))
    await user.click(screen.getByText('Save race goal'))
    expect((await screen.findByText('Sub ' + value)).parentElement).toHaveTextContent(expected)
  })

  it('keeps the picker in range and explains the next marathon review', async () => {
    const user = userEvent.setup()
    render(<Signed><TrainingOutlookBanner planId="first" marathon progression raceAim="03:45:00" outlook={outlook({ goalSeconds: 14340 })} /></Signed>)
    expect(screen.getByText('3:54:00')).toBeVisible()
    expect(screen.getByText('5:19/km')).toBeVisible()
    await user.click(screen.getByText('Edit race goal'))
    await user.selectOptions(screen.getByLabelText('Hours'), '30')
    expect(screen.getByLabelText('Minutes')).toBeDisabled()
    expect(screen.getByLabelText('Seconds')).toHaveValue('0')
    await user.selectOptions(screen.getByLabelText('Hours'), '0')
    expect(screen.getByLabelText('Minutes')).toHaveValue('10')
  })

  it('judges the race goal beside the training target, and says nothing when it cannot', () => {
    const view = render(<Signed><TrainingOutlookBanner planId="first" raceAim="03:45:00" raceAimVerdict="Stretch" outlook={outlook({ goalVerdict: 'OnTrack' })} /></Signed>)
    expect(screen.getByText('Sub 3:45:00').parentElement).toHaveTextContent('Race goal Sub 3:45:00 · a stretch right now')
    expect(screen.getByText(/Training target · Goal looks realistic/)).toBeVisible()
    view.rerender(<Signed><TrainingOutlookBanner planId="first" raceAim="03:45:00" outlook={outlook()} /></Signed>)
    expect(screen.getByText('Sub 3:45:00').parentElement).toHaveTextContent(/^Race goal Sub 3:45:00$/)
  })

  it('reads the race goal from the plan, never from this browser, so clearing storage loses nothing', () => {
    localStorage.clear()
    render(<Signed><TrainingOutlookBanner planId="first" raceAim="03:45:00" outlook={outlook()} /></Signed>)
    expect(screen.getByText('Sub 3:45:00')).toBeVisible()
    expect(localStorage).toHaveLength(0)
  })

  it('shows the saved goal on any device and says when a change was not saved', async () => {
    const user = userEvent.setup()
    server.use(http.put('*/api/v1/me/plans/first/race-aim', () => new HttpResponse(null, { status: 500 })))
    render(<Signed><TrainingOutlookBanner planId="first" raceAim="03:45:00" outlook={outlook()} /></Signed>)
    expect(screen.getByText('Sub 3:45:00')).toBeVisible()
    await user.click(screen.getByText('Edit race goal'))
    await user.click(screen.getByText('Clear race goal'))
    expect(await screen.findByRole('alert')).toBeVisible()
    expect(screen.getByText('Sub 3:45:00')).toBeVisible()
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
