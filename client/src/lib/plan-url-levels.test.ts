import { describe, expect, it } from 'vitest'
import { samePlan } from '../features/account/useCurrentPlan'
import { calendarLinks } from './calendar-links'
import { fromRequest, fromSearchParams, LATEST_PLAN_VERSION, toRequest, toSearchParams, type PlanInputs } from './plan-url'
import type { TrainingLevel } from './types'

const plan: PlanInputs = {
  distanceKm: 42.195, raceDate: '2027-05-09', goalSeconds: 14400, runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'], longRunDay: 'Sunday',
  experience: 'Regular', strengthDays: [], planFrom: '2026-12-28', version: 5, level: 'Hard',
}
const levelFrom = { date: '2027-01-11', km: 42.5, longKm: 16 }
const LEVELS: TrainingLevel[] = ['Easy', 'Medium', 'Hard']
const link = (params: string) => fromSearchParams(new URLSearchParams(params))

describe('how hard a plan is, in its link', () => {
  it('builds new plans with the version that has levels', () => expect(LATEST_PLAN_VERSION).toBe(5))

  it.each(LEVELS.flatMap((level) => [undefined, ...LEVELS].map((workouts) => ({ level, workouts }))))('keeps $level with $workouts workouts through a link and a request', ({ level, workouts }) => {
    const inputs = { ...plan, level, workouts, levelFrom }
    const differs = workouts !== undefined && workouts !== level
    for (const back of [link(toSearchParams(inputs).toString()), fromRequest(toRequest(inputs))]) {
      expect(back).toMatchObject({ version: 5, level, levelFrom })
      expect(back?.workouts).toBe(differs ? workouts : undefined)
    }
    expect(toSearchParams(inputs).has('work')).toBe(differs)
  })

  it('writes short codes', () => {
    const params = toSearchParams({ ...plan, workouts: 'Medium', levelFrom })
    expect([params.get('lvl'), params.get('work'), params.get('lvlfrom')]).toEqual(['hard', 'medium', '2027-01-11,42.5,16'])
    expect(toRequest({ ...plan, workouts: 'Medium', levelFrom })).toMatchObject({ level: 'Hard', workouts: 'Medium', levelFrom: '2027-01-11', levelFromKm: 42.5, levelFromLongKm: 16 })
  })

  it('leaves plans from before levels exactly as they were', () => {
    const old = { ...plan, version: 4, workouts: 'Easy' as const, levelFrom }
    expect(toSearchParams(old).toString()).toBe(toSearchParams({ ...old, level: undefined, workouts: undefined, levelFrom: undefined }).toString())
    expect(Object.keys(toRequest(old)).filter((key) => /level|workouts/.test(key))).toEqual([])
    const read = link(`${toSearchParams(old)}&lvl=hard&work=easy&lvlfrom=2027-01-11,42.5,16`)
    expect(read?.version).toBe(4)
    expect(read).not.toHaveProperty('level')
    expect(read).not.toHaveProperty('levelFrom')
  })

  it.each(['2027-01-12,42.5,16', '2027-01-11,42.5', '2027-01-11,42.5,60', '2027-01-11,-4,2', 'soon,1,1', '2027-01-11,42.5,16,9', ''])('drops a changeover it can’t read, and keeps the plan: %s', (value) => {
    const read = link(`${toSearchParams(plan)}&lvlfrom=${value}`)
    expect(read).toMatchObject({ level: 'Hard', goalSeconds: 14400 })
    expect(read?.levelFrom).toBeUndefined()
  })

  it('reads a version 5 plan that names no level, or one it doesn’t know, as Medium', () => {
    const bare = toSearchParams({ ...plan, version: 4 }).toString().replace('v=4', 'v=5')
    expect(link(bare)?.level).toBe('Medium')
    expect(link(`${bare}&lvl=brutal&work=brutal`)).toMatchObject({ level: 'Medium' })
    // So a saved plan is still recognised as the one on screen, whichever way the API writes it.
    expect(samePlan({ ...toRequest(plan), level: null }, toRequest({ ...plan, level: 'Medium' }))).toBe(true)
    expect(samePlan(toRequest(plan), toRequest({ ...plan, level: 'Medium' }))).toBe(false)
  })

  it('takes the level into a calendar subscription', () => {
    const { feed } = calendarLinks(toRequest({ ...plan, workouts: 'Easy' }), 'km', 'A race', 'https://api.example.test')
    expect(feed).toContain('level=Hard&workouts=Easy')
    expect(feed).not.toContain('levelFrom')
  })
})
