import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import type { ReactNode } from 'react'
import { trainingChanges } from './training-changes'
import { TrainingChange } from './TrainingChange'
import { describe, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import type { PrivateTrainingOutlook } from '../../lib/types'
import { privateTrainingFixture } from '../../test/private-coach-fixture'
import { planFixture, server } from '../../test/server'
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
  it('shows a slower target immediately and offers it only while it is due', () => {
    const { rerender } = render(<Signed><TrainingOutlookBanner planId="first" standard={{ today: '2030-04-18', applied: () => {} }} outlook={outlook({ reviewSlowerGoal: true })} /></Signed>)
    expect(screen.getByText(/Two recent workouts/)).toHaveTextContent('1:07:30')
    expect(screen.getByText('Use suggested time from your runs · 1:07:30')).toBeInTheDocument()
    rerender(<Signed><TrainingOutlookBanner planId="first" outlook={outlook({ reviewSlowerGoal: false })} /></Signed>)
    expect(screen.queryByText(/Two recent workouts/)).not.toBeInTheDocument()
  })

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

  it('offers a private plan the estimated time whatever its runs came from', async () => {
    const user = userEvent.setup()
    const training = { ...privateTrainingFixture(), stravaRuns: 11 }
    render(<Signed><TrainingOutlookBanner planId="first" marathon onTrain={async () => {}} training={training}
      outlook={outlook({ goalSeconds: 12600, lowerSeconds: 13800, centralSeconds: 14100, upperSeconds: 14400 })} /></Signed>)
    await user.click(screen.getByText('Set race goal'))
    await user.click(screen.getByText('Use suggested time from your runs · 3:55:00'))
    expect(screen.getByText('Finish under 3:55:01')).toBeVisible()
  })

  it.each([
    ['the change was saved', 4050, true],
    ['nothing changed', 3600, false],
  ])('looks at the plan when the answer is lost and %s', async (_, goalSeconds, moved) => {
    const user = userEvent.setup()
    let applied = false
    server.use(
      http.post('*/api/v1/me/plans/first/goal/apply', async ({ request }) => (await request.json() as { token?: string }).token
        ? HttpResponse.error()
        : HttpResponse.json({ token: 'review', suggestedGoal: '01:07:30', proposed: { goalPaceSecondsPerKm: 405, paces: [{ zone: 'LongRun', fastestSecondsPerKm: 400, slowestSecondsPerKm: 420 }], weeks: [] } })),
      http.get('*/api/v1/me/plans/first/outlook', () => HttpResponse.json({ outlook: outlook({ goalSeconds }) })))
    render(<Signed><TrainingOutlookBanner planId="first" standard={{ today: '2030-04-18', applied: () => { applied = true } }} outlook={outlook({ goalSeconds: 3600 })} /></Signed>)
    await user.click(screen.getByText('Set race goal'))
    await user.click(screen.getByText(/Use suggested time/))
    await user.click(screen.getByText('Preview training'))
    expect(await screen.findByText(/^Long run ·/)).toBeVisible()
    await user.click(screen.getByText('Train for this goal'))
    if (moved) await waitFor(() => expect(applied).toBe(true))
    else expect(await screen.findByRole('alert')).toBeVisible()
    expect(applied).toBe(moved)
  })

  it('says why a time is refused', async () => {
    const user = userEvent.setup()
    server.use(http.post('*/api/v1/me/plans/first/goal/apply', () => HttpResponse.json({ title: 'One or more fields are invalid.', errors: { chosenAim: ['That time is faster than the world record.'] } }, { status: 400 })))
    render(<Signed><TrainingOutlookBanner planId="first" standard={{ today: '2030-04-18', applied: () => {} }} outlook={outlook()} /></Signed>)
    await user.click(screen.getByText('Set race goal'))
    await user.click(screen.getByText('Preview training'))
    expect(await screen.findByRole('alert')).toHaveTextContent('That time is faster than the world record.')
  })

  it('allows ten seconds after verification and pauses when the runner interacts', () => {
    vi.useFakeTimers()
    try {
      const dismiss = vi.fn()
      const pending = { previous: 14340, target: 13199 }
      const saved = { ...pending, report: { changed: [], from: '', to: '' } }
      const { rerender, unmount } = render(<TrainingChange update={pending} dismiss={dismiss} />)
      act(() => { vi.advanceTimersByTime(12000) })
      expect(dismiss).not.toHaveBeenCalled()
      rerender(<TrainingChange update={saved} dismiss={dismiss} />)
      expect(screen.getByText(/No individual workout/)).toBeVisible()
      act(() => { vi.advanceTimersByTime(9999) })
      expect(dismiss).not.toHaveBeenCalled()
      act(() => { vi.advanceTimersByTime(1) })
      expect(dismiss).toHaveBeenCalledTimes(1)
      unmount()
      render(<TrainingChange update={saved} dismiss={dismiss} />)
      fireEvent.pointerDown(screen.getByRole('dialog'))
      act(() => { vi.advanceTimersByTime(11000) })
      expect(dismiss).toHaveBeenCalledTimes(1)
    } finally { vi.useRealTimers() }
  })

  it('compares each speed zone inside repeats and leaves unchanged runs out', () => {
    const plan = (pace: number) => {
      const week = planFixture.weeks[0]!
      const zones = ['Tempo', 'Interval', 'Race', 'Easy'] as const
      const sessions = zones.map(zone => {
        const work = { kind: 'Run' as const, zone, times: 1, distanceKm: 1, durationSeconds: null,
          fastestSecondsPerKm: pace, slowestSecondsPerKm: pace + 5, effort: null, steps: [] }
        return { ...week.sessions[0]!, type: 'Intervals' as const, title: zone, prescriptionId: zone,
          steps: [{ ...work, kind: 'Repeat' as const, times: 3, zone: null, steps: [work] }] }
      })
      return { ...planFixture, weeks: [{ ...week, sessions }] }
    }
    const result = trainingChanges(plan(310), plan(305), 'km')
    expect(result.changed.map(run => run.title)).toEqual(['Tempo', 'Interval', 'Race'])
    expect(result.changed[0]).toMatchObject({ from: '5:10–5:15/km', to: '5:05–5:10/km' })
    expect(trainingChanges(plan(310), plan(310), 'km').changed).toEqual([])
  })

  it('discards an edited or stale private preview', async () => {
    const user = userEvent.setup()
    server.use(http.post('*/api/v1/me/plans/first/race-aim/preview', () => HttpResponse.json({
      plan: { ...planFixture, goalTime: '03:39:59' }, notes: [], stamp: 'old',
    })), http.put('*/api/v1/me/plans/first/race-aim', () => HttpResponse.json({ code: 'plan_changed' }, { status: 409 })))
    const banner = (plan: typeof planFixture) => <Signed><TrainingOutlookBanner planId="first" marathon privatePlan={plan} onTrain={async () => {}}
      raceAim="03:40:00" outlook={outlook({ goalSeconds: 14340 })} /></Signed>
    const view = render(banner(planFixture))
    await user.click(screen.getByText('Edit race goal'))
    await user.click(screen.getByText('Preview training'))
    await screen.findByText('Train for this goal')
    // The same plan, fetched again in the background, keeps the preview.
    view.rerender(banner(structuredClone(planFixture)))
    expect(screen.getByText('Train for this goal')).toBeVisible()
    view.rerender(banner({ ...planFixture, goalTime: '03:50:00' }))
    expect(screen.queryByText('Train for this goal')).toBeNull()
    view.rerender(banner(planFixture))
    await user.selectOptions(screen.getByLabelText('Minutes'), '41')
    expect(screen.queryByText('Train for this goal')).toBeNull()
    await user.selectOptions(screen.getByLabelText('Minutes'), '40')
    await user.click(screen.getByText('Preview training'))
    await user.click(await screen.findByText('Train for this goal'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Preview training again')
    expect(screen.queryByText('Train for this goal')).toBeNull()
  })

  it('compares the saved workouts and lets the runner reopen the result', async () => {
    const user = userEvent.setup()
    server.use(http.put('*/api/v1/me/plans/first/race-aim', () => HttpResponse.json({ aim: '03:40:00' })))
    const plan = (goalTime: string, pace: number) => {
      const week = planFixture.weeks[0]!
      const session = week.sessions[0]!
      const band = { zone: 'Race' as const, fastestSecondsPerKm: pace, slowestSecondsPerKm: pace + 5 }
      const block = { ...band, kind: 'Run' as const, times: 1, distanceKm: 4, durationSeconds: null, effort: null, steps: [] }
      return { ...planFixture, goalTime, paces: [band], weeks: [{ ...week, sessions: [
        { ...session, title: 'Sunday finish', type: 'LongRunFastFinish' as const, steps: [{ ...block, kind: 'Repeat' as const, zone: null, steps: [block] }] },
        { ...session, prescriptionId: 'unchanged', title: 'Protected trial', steps: [] },
      ] }] }
    }
    render(<Signed><TrainingOutlookBanner planId="first" marathon raceAim="03:40:00" outlook={outlook({ goalSeconds: 14340 })}
      privatePlan={plan('03:59:00', 339)} onTrain={async () => plan('03:39:59', 312)} /></Signed>)
    server.use(http.post('*/api/v1/me/plans/first/race-aim/preview', () => HttpResponse.json({
      plan: plan('03:39:59', 312), notes: ['Your original race shape stays.'], stamp: 'current',
    })))
    await user.click(screen.getByText('Edit race goal'))
    await user.click(screen.getByText('Preview training'))
    expect(await screen.findByText('Your original race shape stays.')).toBeVisible()
    expect(screen.getByRole('list', { name: 'Changed workouts' })).toHaveTextContent('Sunday finish')
    await user.click(screen.getByText('Train for this goal'))
    expect(await screen.findByText('Training updated')).toBeVisible()
    const summary = screen.getByRole('dialog')
    expect(summary).toHaveTextContent('Sunday finish')
    expect(summary).toHaveTextContent('1 workout with new pace targets')
    expect(summary).not.toHaveTextContent('Protected trial')
    await user.click(within(summary).getByText('Done'))
    await user.click(screen.getByText('Review training changes'))
    expect(screen.getByText('Training updated')).toBeVisible()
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
    server.use(http.post('*/api/v1/me/plans/first/race-aim/preview', () => HttpResponse.json({
      plan: { ...planFixture, goalTime: '03:39:59' }, notes: [], stamp: 'checked',
    })))
    await user.click(screen.getByText('Preview training'))
    await screen.findByText('Train for this goal')
    expect(sent).toBeUndefined()
    await user.click(screen.getByText('Train for this goal'))
    await waitFor(() => expect(refreshed).toBe(true))
    expect(sent).toEqual({ aim: '03:40:00', trainFrom: '03:59:00', stamp: 'checked' })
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
