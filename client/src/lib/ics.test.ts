import { describe, expect, it } from 'vitest'
import { planFixture } from '../test/server'
import { buildIcs } from './ics'
import type { SessionStep } from './types'

const now = new Date('2026-10-08T09:00:00Z')

describe('calendar export', () => {
  const ics = buildIcs(planFixture, 'km', now)
  const sessions = planFixture.weeks.flatMap((w) => w.sessions)

  it('creates one all-day event per session', () => {
    expect(ics.match(/BEGIN:VEVENT/g)).toHaveLength(sessions.length)
    expect(ics).toContain('DTSTART;VALUE=DATE:20261213')
  })

  it('uses CRLF line endings throughout', () => {
    expect(ics.replace(/\r\n/g, '')).not.toMatch(/\n/)
  })

  it('folds long lines at 75 octets', () => {
    const longest = Math.max(...ics.split('\r\n').map((l) => new TextEncoder().encode(l).length))
    expect(longest).toBeLessThanOrEqual(75)
  })

  it('escapes commas, semicolons and newlines in text', () => {
    const tricky = {
      ...planFixture,
      weeks: [{ ...planFixture.weeks[0]!, sessions: [{ ...planFixture.weeks[0]!.sessions[0]!, title: 'Hills, then; more' }] }],
    }
    expect(buildIcs(tricky, 'km', now)).toContain('SUMMARY:Hills\\, then\\; more')
  })

  it('gives a session already run the pace it asked for then, not the plan’s pace now', () => {
    const session = { ...planFixture.weeks[0]!.sessions.find(s => s.zone && s.distanceKm > 0)!, steps: [] }
    const past = { ...session, targetPace: { zone: session.zone!, fastestSecondsPerKm: 401, slowestSecondsPerKm: 409 } }
    const of = (value: typeof session) => buildIcs({ ...planFixture, weeks: [{ ...planFixture.weeks[0]!, sessions: [value] }] }, 'km', now)
    expect(of(past)).toContain('6:41–6:49/km')
    expect(of(session)).not.toContain('6:41–6:49/km')
  })

  it('writes distances and paces in the chosen units', () => {
    expect(buildIcs(planFixture, 'mi', now)).toMatch(/\/mi/)
  })

  it.each([false, true])('does not add a zone pace to an effort-only work block (nested: %s)', nested => {
    const work: SessionStep = {
      kind: 'Run', distanceKm: 5, durationSeconds: null, zone: 'Interval', fastestSecondsPerKm: null,
      slowestSecondsPerKm: null, effort: 'Benchmark: hard even effort; record elapsed time.', times: 1, steps: [],
    }
    const easy: SessionStep = { ...work, kind: 'WarmUp', distanceKm: 2, zone: 'Easy', fastestSecondsPerKm: 375, slowestSecondsPerKm: 415, effort: null }
    const stages = nested ? [{ ...work, kind: 'Repeat' as const, distanceKm: null, zone: null, times: 2, steps: [work] }] : [easy, work, { ...easy, kind: 'CoolDown' as const, distanceKm: 1 }]
    const plan = {
      ...planFixture, paces: [{ zone: 'Interval' as const, fastestSecondsPerKm: 330, slowestSecondsPerKm: 345 }],
      weeks: [{ ...planFixture.weeks[0]!, sessions: [{ ...planFixture.weeks[0]!.sessions[0]!, title: 'Synthetic benchmark', zone: 'Interval' as const, distanceKm: nested ? 10 : 8,
        detail: 'Record elapsed time for the continuous benchmark block.', steps: stages }] }],
    }

    const exported = buildIcs(plan, 'km', now).replace(/\r\n /g, '')
    expect(exported.split('\r\n').find(line => line.startsWith('SUMMARY:'))).toBe(`SUMMARY:Synthetic benchmark · ${nested ? 10 : 8} km`)
    expect(exported).not.toContain('5:30–5:45')
    expect(exported).toContain('DESCRIPTION:Record elapsed time for the continuous benchmark block.')
  })

  it.each([false, true])('keeps zone guidance for paced and legacy sessions (legacy: %s)', legacy => {
    const work: SessionStep = {
      kind: 'Run', distanceKm: 5, durationSeconds: null, zone: 'Interval', fastestSecondsPerKm: 330,
      slowestSecondsPerKm: 345, effort: 'Controlled', times: 1, steps: [],
    }
    const plan = {
      ...planFixture, paces: [{ zone: 'Interval' as const, fastestSecondsPerKm: 330, slowestSecondsPerKm: 345 }],
      weeks: [{ ...planFixture.weeks[0]!, sessions: [{ ...planFixture.weeks[0]!.sessions[0]!, title: 'Synthetic paced work', zone: 'Interval' as const, distanceKm: 5, steps: legacy ? [] : [work] }] }],
    }
    const exported = buildIcs(plan, 'km', now).replace(/\r\n /g, '')
    expect(exported.split('\r\n').find(line => line.startsWith('SUMMARY:'))).toBe('SUMMARY:Synthetic paced work · 5 km at 5:30–5:45/km')
  })
})
