import './app-styles'
import { createRoot } from 'react-dom/client'
import { accountsOff, AuthContext, type Auth } from '../../src/app/auth-context'
import { BuilderForm } from '../../src/features/builder/BuilderForm'
import { NextGoals } from '../../src/features/journey/NextGoals'
import type { PlanPreset } from '../../src/features/journey/next-plan'
import { useState } from 'react'

/** The real next-goals card, and the real wizard it opens, with synthetic answers from the API. Excluded from dist. */
const goal = (distanceKm: number, time: string, feasibility: string, isMilestone = false) => ({ distanceKm, goal: time, feasibility, isMilestone })
const replies: Record<string, unknown> = {
  '/api/v1/me/journey/next-goals': {
    raceName: 'Synthetic Marathon', distanceKm: 42.195, finishTime: '04:07:30', raceDate: '2027-02-21',
    goals: {
      recommended: goal(42.195, '04:00:00', 'Ambitious', true),
      sameDistance: [goal(42.195, '04:05:00', 'Realistic'), goal(42.195, '04:00:00', 'Ambitious', true), goal(42.195, '03:50:00', 'Aggressive'), goal(42.195, '03:45:00', 'BigReach')],
      otherDistances: [goal(5, '00:25:20', 'Realistic'), goal(10, '00:52:40', 'Realistic'), goal(21.0975, '01:56:00', 'Realistic')], weeks: 16, startOn: '2027-03-22',
    },
    defaults: { runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'], longRunDay: 'Sunday', strengthDays: [], experience: 'Regular', currentWeeklyKm: 38.4 },
  },
  '/api/v1/plans/goal': {
    verdict: 'AtRisk', feasibility: 'Aggressive', fitnessToday: '04:07:30', suggestedGoal: '04:05:00',
    summary: '3:50:00 is aggressive: it asks for more than training usually brings in this time. 4:05:00 is a more realistic goal. Your plan keeps your goal until you change it.',
    reasons: [{ code: 'fitness-today', message: 'Your 42.2 km in 4:07:30 points to about 4:07:30 for this race today. 3:50:00 is 7.1% faster than that.' }],
    factors: [{ kind: 'Speed', level: 'NeedsWork' }, { kind: 'WeeklyDistance', level: 'Developing' }, { kind: 'RaceExperience', level: 'Strong' }, { kind: 'PreparationTime', level: 'Good' }],
    options: [{ goal: '04:05:00', feasibility: 'Realistic' }, { goal: '04:00:00', feasibility: 'Ambitious' }, { goal: '03:50:00', feasibility: 'Aggressive' }, { goal: '03:45:00', feasibility: 'BigReach' }],
    steps: [],
  },
}
const real = window.fetch.bind(window)
window.fetch = async (input, init) => {
  const path = new URL(input instanceof Request ? input.url : String(input), location.href).pathname
  return path in replies ? new Response(JSON.stringify(replies[path]), { headers: { 'Content-Type': 'application/json' } }) : real(input, init)
}
const auth: Auth = { ...accountsOff, enabled: true, account: { name: 'Synthetic runner', email: 'qa@example.test' }, getToken: () => Promise.resolve('synthetic') }

export function Fixture() {
  const [preset, setPreset] = useState<PlanPreset | null>(null)
  return <main style={{ padding: '1rem' }}>
    {preset
      ? <BuilderForm races={{ kind: 'ready', races: [] }} onRetryRaces={() => undefined} initial={null} preset={preset} units="km" busy={false} serverErrors={{}} today="2027-02-25" onSubmit={() => undefined} />
      : <NextGoals units="km" today="2027-02-25" onStart={setPreset} />}
  </main>
}
createRoot(document.getElementById('root')!).render(<AuthContext.Provider value={auth}><Fixture /></AuthContext.Provider>)
