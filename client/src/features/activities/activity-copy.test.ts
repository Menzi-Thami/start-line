import { describe, expect, it } from 'vitest'
import type { Activity } from '../../lib/types'
import longRunFixture from '../../test/fixtures/activity-long-run.json'
import tempoFixture from '../../test/fixtures/activity-tempo.json'
import { actualLine, distanceDifference, halvesSummary, plannedLine } from './activity-copy'

// Real API responses: a Comrades long run run quicker than planned, and a tempo that started fast.
const longRun = longRunFixture as Activity
const tempo = tempoFixture as Activity
const plan = longRun.plan!

describe('planned versus actual', () => {
  it('reads like the plan and the watch', () => {
    expect(plannedLine(plan, 'km')).toBe('14 km at 7:21–8:10/km')
    expect(actualLine(plan, 'km')).toBe('15.4 km at 6:40/km')
    expect(distanceDifference(plan, 'km')).toBe('+1.4 km')
  })

  it('describes a structured session by its work', () => {
    expect(plannedLine(tempo.plan!, 'km')).toBe('6.5 km with 3.2 km at 6:08–6:25/km')
    expect(plannedLine({ ...tempo.plan!, shape: 'Reps', workKm: 5, repMetres: 1000 }, 'km')).toBe('6.5 km with 5 × 1 km at 6:08–6:25/km')
    expect(plannedLine({ ...tempo.plan!, shape: 'ByEffort', targetFastestSecondsPerKm: null, targetSlowestSecondsPerKm: null }, 'km')).toBe('6.5 km')
  })

  it('takes the difference from the distances on screen', () => {
    expect(distanceDifference({ ...plan, plannedKm: 14, actualKm: 13.96 }, 'km')).toBe('as planned')
    // 0.88 km apart, but the runner sees 20.3 and 21.1.
    expect(distanceDifference({ ...plan, plannedKm: 21.14, actualKm: 20.26, distanceDifferenceKm: -0.88 }, 'km')).toBe('−0.8 km')
  })
})

describe('splits', () => {
  it('names the fade, the negative split and the even run', () => {
    const halves = longRun.halves
    expect(halvesSummary({ ...halves, verdict: 'PositiveSplit', secondHalfSlowerBySecondsPerKm: 12.4 }, 'km')).toBe('Second half 12 s/km slower.')
    expect(halvesSummary({ ...halves, verdict: 'NegativeSplit', secondHalfSlowerBySecondsPerKm: -8 }, 'km')).toBe('Second half 8 s/km faster: a negative split.')
    expect(halvesSummary({ ...halves, verdict: 'Even', secondHalfSlowerBySecondsPerKm: 1 }, 'km')).toBe('Even halves: nicely paced.')
  })
})
