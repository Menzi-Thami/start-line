import { describe, expect, it } from 'vitest'
import { formatStepTime, stepText } from './session-steps'
import type { SessionStep } from './types'

const step = (overrides: Partial<SessionStep>): SessionStep => ({
  kind: 'Run',
  distanceKm: null,
  durationSeconds: null,
  zone: null,
  fastestSecondsPerKm: null,
  slowestSecondsPerKm: null,
  effort: null,
  times: 1,
  steps: [],
  ...overrides,
})

describe('a session, step by step', () => {
  it('gives a tempo by time, and hills and strides by feel', () => {
    expect(stepText(step({ durationSeconds: 1200, zone: 'Tempo', fastestSecondsPerKm: 310, slowestSecondsPerKm: 320 }), 'km')).toBe(
      '20 min at tempo pace · 5:10–5:20/km',
    )
    expect(stepText(step({ durationSeconds: 60, zone: 'Interval', effort: 'Uphill, hard but controlled' }), 'km')).toBe('60 s: uphill, hard but controlled')
    expect(stepText(step({ kind: 'Recover', effort: 'Jog back down' }), 'km')).toBe('Jog back down')
    expect(stepText(step({ durationSeconds: 20, effort: 'Stride: quick and relaxed' }), 'km')).toBe('20 s: stride: quick and relaxed')
  })

  it('gives every hard bit and every jog a pace to hold on a watch', () => {
    expect(
      stepText(step({ durationSeconds: 60, zone: 'Interval', fastestSecondsPerKm: 280, slowestSecondsPerKm: 290, effort: 'Hard' }), 'km'),
    ).toBe('60 s at interval pace (hard) · 4:40–4:50/km')
    expect(
      stepText(step({ kind: 'Recover', durationSeconds: 60, zone: 'Recovery', fastestSecondsPerKm: 370, slowestSecondsPerKm: 400, effort: 'Easy' }), 'km'),
    ).toBe('60 s easy · 6:10–6:40/km')
    expect(stepText(step({ kind: 'Recover', durationSeconds: 60, effort: 'Walk back' }), 'km')).toBe('60 s walk back')
  })

  it('speaks miles to runners who use them', () => {
    expect(stepText(step({ distanceKm: 1.609344, zone: 'Race', fastestSecondsPerKm: 300, slowestSecondsPerKm: 300 }), 'mi')).toBe('1 mi at race pace · 8:03/mi')
  })

  it('says a time the way a runner would', () => {
    expect([30, 60, 90, 120, 150, 1500, 3900].map(formatStepTime)).toEqual(['30 s', '60 s', '90 s', '2 min', '2.5 min', '25 min', '1 h 5 min'])
  })
})
