import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { planFixture } from '../../test/server'
import type { TrainingPlan } from '../../lib/types'
import { MarathonTaper } from './MarathonTaper'

function marathon(distances: number[]): TrainingPlan {
  const week = planFixture.weeks[0]!
  const session = week.sessions[0]!
  const date = (i: number) => new Date(Date.UTC(2027, 0, 4 + 7 * i)).toISOString().slice(0, 10)
  return {
    ...planFixture, category: 'Marathon', startDate: date(0), race: { ...planFixture.race, date: '2027-01-31' },
    paces: [{ zone: 'LongRun', fastestSecondsPerKm: 350, slowestSecondsPerKm: 370 }],
    weeks: distances.map((km, i) => ({
      ...week, startDate: date(i), sessions: [
        { ...session, type: 'LongRun', date: date(i), distanceKm: km, targetPace: null },
        { ...session, type: 'Strength', date: date(i), distanceKm: 7 },
        ...(i === 3 ? [{ ...session, type: 'Race' as const, date: '2027-01-31', distanceKm: 42.195 }] : []),
      ],
    })),
  }
}

describe('Marathon taper', () => {
  it('counts training only and estimates time from the long run zone', () => {
    render(<MarathonTaper plan={marathon([30, 21, 15, 6])} units="km" />)
    expect(screen.getByText(/drops each week/)).toBeInTheDocument()
    expect(screen.getByText(/Race week/)).toHaveTextContent('20% of peak')
    expect(screen.getByText(/Longest scheduled/)).toHaveTextContent('3:00:00')
  })

  it('reports a rebound on a private schedule and avoids judging incomplete plans', () => {
    const plan = { ...marathon([30, 20, 22, 7]), isPrivate: true }
    const { rerender } = render(<MarathonTaper plan={plan} units="mi" />)
    expect(screen.getByText(/doesn’t drop/)).toBeInTheDocument()
    rerender(<MarathonTaper plan={{ ...plan, weeks: plan.weeks.slice(1) }} units="mi" />)
    expect(screen.getByText(/enough full weeks/)).toBeInTheDocument()
    rerender(<MarathonTaper plan={{ ...plan, category: 'HalfMarathon' }} units="mi" />)
    expect(screen.queryByText(/long run and taper/)).toBeNull()
  })
})
