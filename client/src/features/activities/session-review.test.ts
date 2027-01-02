import { describe, expect, it } from 'vitest'
import type { Activity } from '../../lib/types'
import { paceOutlook, sessionReview, trialKm, trialReview } from './session-review'

const run = {
  kind: 'Run', localDate: '2027-01-02', distanceKm: 7.84, elapsedSeconds: 3020,
  plan: { title: '5 km time trial', plannedKm: 9, goalPaceSecondsPerKm: 310, nextTitle: 'Long run', nextDate: '2027-01-03' },
  detected: { type: 'Intervals', workParts: 5, workKm: 4.8, workPaceSecondsPerKm: 303 },
  bestEfforts: [],
  splits: [446, 452, 382, 295, 299, 328, 322].map((paceSecondsPerKm, i) => ({ number: i + 1, distanceKm: 1, paceSecondsPerKm })),
} as unknown as Activity

describe('workout coaching', () => {
  it('never adds separate faster sections to award a time', () => {
    expect(trialKm(run)).toBe(5)
    const review = trialReview(run, 5, 'km')
    expect(review.result).toContain('No separate')
    expect(review.evidence.join(' ')).toContain('4.8 km at 5:03/km')
    expect(review.evidence.join(' ')).toContain('4:57/km, then 5:25/km')
    expect(review.action).toContain('skip the fast finish')
  })
  it('uses elapsed best effort, including stops, and compares like distances', () => {
    const bestEfforts = [{ distanceMetres: 1000, seconds: 290 }, { distanceMetres: 5000, seconds: 1560, previousBestSeconds: 1620 }] as Activity['bestEfforts']
    const review = trialReview({ ...run, bestEfforts }, 5, 'km')
    expect(review.result).toContain('26:00 elapsed · 5:12/km')
    expect(review.evidence.join(' ')).toContain('1:00 faster')
    expect(trialReview({ ...run, bestEfforts }, 5, 'mi').result).toContain('8:22/mi')
  })
  it('keeps race day separate and uses a whole exact recording without a best', () => {
    expect(trialKm({ ...run, plan: { ...run.plan!, sessionType: 'Race' } })).toBeNull()
    expect(trialReview({ ...run, distanceKm: 5, elapsedSeconds: 1590 }, 5, 'km').result).toContain('26:30')
  })
  it('compares long-run ends and avoids invented reps', () => {
    const review = (sessionType: NonNullable<Activity['plan']>['sessionType']) => sessionReview({ ...run, plan: { ...run.plan!, sessionType } }, 'km', null).join(' ')
    expect(review('LongRun')).toContain('First and last')
    expect(review('Intervals')).toContain('watch laps')
    expect(review('Recovery')).toContain('recovery day')
    expect(review('Tempo')).toContain('even')
    expect(review('RacePace')).toContain('goal pace')
  })
})

it('keeps a speed projection separate from marathon readiness and rejects invalid ranges', () => {
  const sample = {
    status: 'Estimate', evidenceCount: 1, projectionOnly: true, confidence: 'Low',
    centralSeconds: 13500, lowerSeconds: 13200, upperSeconds: 13800,
    goalSeconds: 13200, goalVerdict: 'NotAssessed', summary: '', reasons: [],
  } as const
  const outlook = { ...sample, reasons: [] }
  expect(paceOutlook(outlook, 42.195, 'km')?.finish).toBe('3:45:00 · 5:20/km')
  expect(paceOutlook(outlook, 42.195, 'km')?.label).toBe('Provisional speed projection')
  expect(paceOutlook({ ...outlook, lowerSeconds: 13600 }, 42.195, 'km')).toBeNull()
  expect(paceOutlook({ ...outlook, evidenceCount: 0 }, 42.195, 'km')).toBeNull()
})
