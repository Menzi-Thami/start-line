import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { PersonalCoach } from '../../lib/types'
import { PersonalCoachCard } from './PersonalCoachCard'

// A made-up week: no runner's data.
const coach = (overrides: Partial<NonNullable<PersonalCoach['latest']>> = {}): PersonalCoach => ({
  latest: {
    weekStart: '2026-10-12', verdict: 'Ease', easeSignals: ['Sleep averaged 5.0 hours.'], flags: ['Easy run (Wed 14 Oct): 40% of it above 150 bpm. Easy should stay under.'],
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
    expect(screen.getByText('Easing off this week.')).toBeTruthy()
    expect(screen.getAllByText(/15% shorter/).length).toBeGreaterThan(0)
    expect(screen.getByText('Sleep averaged 5.0 hours.')).toBeTruthy()
    expect(screen.getByText('Last week you ran 31.5 km. Planned runs done: 4 of 5 (30 km planned).')).toBeTruthy()
    expect(screen.getByText('Changes your coach has made (1)')).toBeTruthy()
  })

  it('says plainly when nothing changes, and reports a time trial', () => {
    render(<PersonalCoachCard coach={coach({ verdict: 'Progress', easeSignals: [], flags: [], change: { kind: 'None', summary: '' },
      timeTrial: { metres: 5000, seconds: 1380, vdot: 42.3, predictedHalfSeconds: 6348 } })} />)
    expect(screen.getByText('Keep building consistently.')).toBeTruthy()
    expect(screen.getByText(/Your weekly review is ready/)).toBeTruthy()
    expect(screen.getByText(/5 km in 23:00, which predicts about 1:45:48/)).toBeTruthy()
  })

  it('gives the week in miles for a miles runner', () => {
    render(<PersonalCoachCard coach={coach()} units="mi" />)
    expect(screen.getByText('Last week you ran 19.6 mi. Planned runs done: 4 of 5 (18.6 mi planned).')).toBeTruthy()
  })

  it('renders nothing before the first review', () => {
    const { container } = render(<PersonalCoachCard coach={{ latest: null, changes: [] }} />)
    expect(container.innerHTML).toBe('')
  })
})
