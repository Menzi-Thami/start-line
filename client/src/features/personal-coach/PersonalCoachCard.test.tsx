import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { PersonalCoach, PrivateSession } from '../../lib/types'
import { ApiError } from '../../lib/api-client'
import { PersonalCoachCard } from './PersonalCoachCard'

// A made-up week: no runner's data.
const coach = (overrides: Partial<NonNullable<PersonalCoach['latest']>> = {}): PersonalCoach => ({
  latest: {
    weekStart: '2026-10-12', verdict: 'Ease', easeSignals: ['Sleep averaged 5.0 hours.'], flags: ['Easy run (Wed 14 Oct): 40% of recorded time above an estimated 150 bpm easy-effort guide.'],
    wins: ['Threshold 3 x 8 min: work pace held for 24 of 24 min.'],
    signals: { plannedKm: 30, doneKm: 31.5, runsDone: 4, runsPlanned: 5, sleepHours: 5, restingHeartRateChange: 1 },
    change: { kind: 'LighterWeek', summary: 'This week’s easy and long runs are 15% shorter.' }, timeTrial: null, ...overrides,
  },
  changes: [{ weekStart: '2026-10-12', at: '2026-10-19T07:00:00Z', kind: 'LighterWeek', summary: 'This week’s easy and long runs are 15% shorter.' }],
})

describe('PersonalCoachCard', () => {
  it('shows the call, what changed, what to watch and the change history', () => {
    render(<PersonalCoachCard coach={coach()} />)
    expect(screen.getByRole('heading', { name: 'Your coach’s week' })).toBeTruthy()
    expect(screen.getByText('Ease off next week.')).toBeTruthy()
    expect(screen.getAllByText(/15% shorter/).length).toBeGreaterThan(0)
    expect(screen.getByText('Sleep averaged 5.0 hours.')).toBeTruthy()
    expect(screen.getByText('Reviewed: 12 Oct–18 Oct 2026')).toBeTruthy()
    expect(screen.getByText('Garmin recorded 31.5 km across the whole week. Matched plan sessions: 4 of 5 (30 km scheduled).')).toBeTruthy()
    expect(screen.getByText('Coach changes in your plan (1)')).toBeTruthy()
  })

  it('says plainly when nothing changes, and reports a time trial', () => {
    render(<PersonalCoachCard coach={coach({ verdict: 'Progress', easeSignals: [], flags: [], change: { kind: 'None', summary: '' },
      timeTrial: { metres: 5000, seconds: 1380, vdot: 42.3, predictedHalfSeconds: 6348 } })} />)
    expect(screen.getByText('Keep building consistently.')).toBeTruthy()
    expect(screen.getByText(/Based on the Garmin data available for that week/)).toBeTruthy()
    expect(screen.getByText('Keep next week as planned.')).toBeTruthy()
    expect(screen.getByText(/5 km in 23:00, which predicts about 1:45:48 for a flat half/)).toBeTruthy()
  })

  it('predicts the runner’s own race when the review knows its distance', () => {
    render(<PersonalCoachCard coach={coach({ timeTrial: { metres: 10000, seconds: 2940, vdot: 42.3, predictedHalfSeconds: 6348, predictedRaceSeconds: 13260, raceKm: 42.195 } })} />)
    expect(screen.getByText(/10 km in 49:00, which predicts about 3:41:00 for your race/)).toBeTruthy()
  })

  it('offers a pending suggestion without changing anything until the runner answers', async () => {
    const onAnswer = vi.fn().mockResolvedValue(undefined)
    const suggestion = { weekStart: '2026-10-12', forWeek: '2026-10-19', kind: 'LighterWeek' as const, summary: 'Make next week’s easy and long runs 15% shorter.', status: 'Pending' as const }
    render(<PersonalCoachCard coach={{ ...coach(), changes: [], suggestion }} onAnswer={onAnswer} />)
    expect(screen.getByText('Suggested for the week of 19 Oct:')).toBeTruthy()
    expect(screen.getByText('Nothing changes unless you accept.')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: 'Keep my plan' }))
    await waitFor(() => expect(onAnswer).toHaveBeenCalledWith('2026-10-12', false))
    fireEvent.click(screen.getByRole('button', { name: 'Accept change' }))
    await waitFor(() => expect(onAnswer).toHaveBeenCalledWith('2026-10-12', true))
  })

  it('lists every run a new marathon target would change before the runner accepts', () => {
    const run = (pace: number): PrivateSession => ({ id: 'tempo', date: '2026-10-22', type: 'Tempo', title: 'Tempo', targetRpe: 6,
      steps: [{ kind: 'Run', distanceKm: 6, durationSeconds: null, zone: 'Tempo', fastestSecondsPerKm: pace, slowestSecondsPerKm: pace + 10, effort: null, times: 1, steps: [] }] })
    const suggestion = { weekStart: '2026-10-12', forWeek: '2026-10-19', kind: 'MarathonGoal' as const, summary: 'Train for 3:55.', status: 'Pending' as const,
      edits: [{ sessionId: 'tempo', before: run(320), after: run(316), reason: '' }] }
    render(<PersonalCoachCard coach={{ ...coach(), changes: [], suggestion }} onAnswer={vi.fn()} />)
    expect(screen.getByText('What changes (1)').closest('details')).toHaveTextContent('5:16')
  })

  it('says what happened to an answered or lapsed suggestion, and when saving fails', async () => {
    const base = { weekStart: '2026-10-12', forWeek: '2026-10-19', kind: 'Paces' as const, summary: 'Make paces 3 s/km quicker.' }
    const { rerender } = render(<PersonalCoachCard coach={{ ...coach(), suggestion: { ...base, status: 'Accepted' } }} />)
    expect(screen.getByText('Accepted for the week of 19 Oct:')).toBeTruthy()
    rerender(<PersonalCoachCard coach={{ ...coach(), suggestion: { ...base, status: 'Declined' } }} />)
    expect(screen.getByText('You kept your plan as written for the week of 19 Oct.')).toBeTruthy()
    rerender(<PersonalCoachCard coach={{ ...coach(), suggestion: { ...base, status: 'Expired' } }} />)
    expect(screen.getByText(/wasn’t used\. Your plan stayed as written/)).toBeTruthy()
    rerender(<PersonalCoachCard coach={{ ...coach(), suggestion: { ...base, status: 'Pending' } }} onAnswer={vi.fn().mockRejectedValue(new Error('offline'))} />)
    fireEvent.click(screen.getByRole('button', { name: 'Accept change' }))
    expect(await screen.findByRole('alert')).toBeTruthy()
  })

  it('shows pace achieved alongside excessive effort without offering harder training', () => {
    render(<PersonalCoachCard coach={{ ...coach({ verdict: 'Hold', easeSignals: [],
      flags: ['Effort on Tue 13 Oct: Tempo reps felt 9/10 against 6/10 planned. Keep the current work paces.'],
      wins: ['Tempo reps: work pace held for 24 of 24 min.'], change: { kind: 'None', summary: '' } }), changes: [] }} />)
    expect(screen.getByText('Holding steady.')).toBeVisible()
    expect(screen.getByText(/work pace held for 24 of 24 min/)).toBeVisible()
    expect(screen.getByText(/felt 9\/10 against 6\/10 planned/)).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Accept change' })).not.toBeInTheDocument()
  })

  it('withdraws an older faster suggestion that needs review and keeps the owner in control', async () => {
    const onAnswer = vi.fn().mockResolvedValue(undefined)
    render(<PersonalCoachCard coach={{ ...coach({ verdict: 'Hold', change: { kind: 'None', summary: '' } }), changes: [],
      suggestion: { weekStart: '2026-10-12', forWeek: '2026-10-19', kind: 'Paces', status: 'NeedsReview',
        summary: 'Your effort or pain feedback no longer supports faster paces. Keep your current paces and review the next coach suggestion.' } }} onAnswer={onAnswer} />)
    expect(screen.getByText('Review needed:')).toBeVisible()
    expect(screen.queryByRole('button', { name: 'Accept change' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Keep my plan' }))
    await waitFor(() => expect(onAnswer).toHaveBeenCalledWith('2026-10-12', false))
    expect(onAnswer).not.toHaveBeenCalledWith('2026-10-12', true)
  })

  it('explains a feedback conflict if the rating changed after the card loaded', async () => {
    render(<PersonalCoachCard coach={{ ...coach(), suggestion: { weekStart: '2026-10-12', forWeek: '2026-10-19', kind: 'Paces',
      status: 'Pending', summary: 'Try work paces 3 s/km quicker.' } }}
      onAnswer={vi.fn().mockRejectedValue(new ApiError('Your latest effort feedback no longer supports faster paces.', 409))} />)
    fireEvent.click(screen.getByRole('button', { name: 'Accept change' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Your latest effort feedback no longer supports faster paces.')
    expect(screen.getByRole('button', { name: 'Keep my plan' })).toBeEnabled()
  })

  it('gives the week in miles for a miles runner', () => {
    render(<PersonalCoachCard coach={coach()} units="mi" />)
    expect(screen.getByText('Garmin recorded 19.6 mi across the whole week. Matched plan sessions: 4 of 5 (18.6 mi scheduled).')).toBeTruthy()
  })

  it('keeps a partial first week and an unverified session distinct from the whole-week Garmin distance', () => {
    render(<PersonalCoachCard coach={coach({ verdict: 'Hold', change: { kind: 'None', summary: '' }, flags: [], easeSignals: [], wins: [],
      signals: { plannedKm: 12, doneKm: 28.4, runsDone: 0, runsPlanned: 1, sleepHours: null, restingHeartRateChange: null },
      evidenceNotes: ['This plan covers only part of the reviewed week, from Sun 18 Oct. Earlier Garmin runs count in the weekly total, outside this plan’s session count.'] })} />)
    expect(screen.getByText(/28.4 km across the whole week/)).toBeTruthy()
    expect(screen.getByText(/Matched plan sessions: 0 of 1 \(12 km scheduled\)/)).toBeTruthy()
    expect(screen.getByText(/only part of the reviewed week/)).toBeTruthy()
    expect(screen.getByText(/Unmatched sessions need confirmation/)).toBeTruthy()
    expect(screen.queryByRole('heading', { name: 'Worth noting' })).toBeNull()
    expect(screen.queryByText(/Last week/)).toBeNull()
  })

  it('presents missing distance as incomplete evidence and the heart-rate cap as an estimate', () => {
    render(<PersonalCoachCard coach={coach({ evidenceNotes: ['A Garmin recording has heart-rate or pace data without a usable distance. The recorded distance total may be incomplete.'] })} />)
    expect(screen.getByText(/total may be incomplete/)).toBeTruthy()
    expect(screen.getByText(/guides are estimated/)).toBeTruthy()
  })

  it('counts a partial matched recording separately from the distance completion threshold', () => {
    render(<PersonalCoachCard coach={coach({ flags: [], easeSignals: [], wins: [],
      signals: { plannedKm: 12, doneKm: 5, runsDone: 0, runsMatched: 1, runsPlanned: 1, sleepHours: null, restingHeartRateChange: null },
      evidenceNotes: ['Easy long run (Sun 18 Oct): Garmin recorded 5 km of 12 km scheduled.'] })} />)
    expect(screen.getByText(/Matched plan sessions: 1 of 1/)).toBeTruthy()
    expect(screen.getByText(/5 km of 12 km scheduled/)).toBeTruthy()
    expect(screen.queryByText(/Unmatched sessions/)).toBeNull()
  })

  it('renders nothing before the first review', () => {
    const { container } = render(<PersonalCoachCard coach={{ latest: null, changes: [] }} />)
    expect(container.innerHTML).toBe('')
  })
})
