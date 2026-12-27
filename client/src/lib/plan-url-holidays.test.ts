import { describe, expect, it } from 'vitest'
import { samePlan } from '../features/account/useCurrentPlan'
import { holidayProblem } from '../features/builder/holiday-rules'
import { calendarLinks } from './calendar-links'
import { fromRequest, fromSearchParams, toRequest, toSearchParams, type PlanInputs } from './plan-url'

const plan: PlanInputs = {
  raceName: 'Spring half', distanceKm: 21.0975, raceDate: '2027-02-28', goalSeconds: 6900, runDays: ['Tuesday', 'Thursday', 'Sunday'], longRunDay: 'Sunday',
  experience: 'Regular', strengthDays: [], version: 3,
}
const holidays = [{ from: '2026-11-23', back: '2026-11-30', activity: 'Rest' as const }, { from: '2026-12-20', back: '2026-12-28', activity: 'LightRunning' as const }]

describe('holidays in a plan', () => {
  it('survive a reload through the address bar and the request', () => {
    const link = toSearchParams({ ...plan, holidays })
    expect(link.get('away')).toBe('2026-11-23.2026-11-30.rest_2026-12-20.2026-12-28.light')
    expect(fromSearchParams(link)?.holidays).toEqual(holidays)
    expect(fromRequest(toRequest({ ...plan, holidays }))?.holidays).toEqual(holidays)
    expect(toRequest(plan)).not.toHaveProperty('holidays')
  })

  it('drops anything malformed rather than guessing', () => {
    expect(fromSearchParams(new URLSearchParams(`${toSearchParams(plan)}&away=soon_2026-11-30.2026-11-23.rest_2026-11-23.2026-11-30.party`))?.holidays).toBeUndefined()
  })

  it('never make a saved plan look like a different one', () => {
    expect(samePlan(toRequest({ ...plan, holidays }), toRequest(plan))).toBe(true)
  })

  it('reach the calendar feed', () => {
    const feed = new URL(calendarLinks(toRequest({ ...plan, holidays }), 'km', 'Plan', 'http://localhost').feed)
    expect(feed.searchParams.get('holidays[1].from')).toBe('2026-12-20')
    expect(feed.searchParams.get('holidays[1].activity')).toBe('LightRunning')
  })

  it.each([
    [[{ from: '2026-11-23', back: '', activity: 'Rest' as const }], /both dates/],
    [[{ from: '2026-11-23', back: '2026-11-23', activity: 'Rest' as const }], /after your holiday starts/],
    [[{ from: '2027-02-20', back: '2027-03-05', activity: 'Rest' as const }], /race falls during/],
    [[{ from: '2026-11-23', back: '2026-11-30', activity: 'Rest' as const }, { from: '2026-11-28', back: '2026-12-02', activity: 'Rest' as const }], /overlap/],
  ])('are checked before the plan is built', (wrong, words) => {
    expect(holidayProblem(wrong, '2026-10-08', '2027-02-28')).toMatch(words)
    expect(holidayProblem(holidays, '2026-10-08', '2027-02-28')).toBeUndefined()
  })
})
