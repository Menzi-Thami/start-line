import { useState } from 'react'
import { createRoot } from 'react-dom/client'
import type { BreakPreview, TrainingBreak, TrainingPlan } from '../../src/lib/types'
import plan from '../../src/test/fixtures/plan-5k.json'
import { daysBetween } from '../../src/features/plan/break-math'
import { ChangePlan } from '../../src/features/plan/ChangePlan'
import type { BreakActions } from '../../src/features/plan/PlanBreak'
import { BreakCard } from '../../src/features/runner-home/BreakCard'
import '@fontsource/instrument-serif'
import '@fontsource-variable/instrument-sans'
import '../../src/styles/tokens.css'
import '../../src/styles/app.css'
import '../../src/styles/polish.css'
import '../../src/styles/skin.css'

// Served only by Playwright's local Vite server: the real screens with a synthetic plan API. ?today= moves the day on.
const fixture = plan as unknown as TrainingPlan
const today = new URLSearchParams(window.location.search).get('today') ?? '2026-10-22'
const kept = sessionStorage.getItem('breaks')

export function PlanABreak() {
  const [breaks, setBreaks] = useState<TrainingBreak[]>(kept ? JSON.parse(kept) as TrainingBreak[] : [])
  const keep = (next: TrainingBreak[]) => { sessionStorage.setItem('breaks', JSON.stringify(next)); setBreaks(next) }
  const before = { goal: '00:25:00', feasibility: 'Realistic', raceDate: fixture.race.date, returnWeekKm: 24, firstLongRunKm: 10, firstLongRunOn: null } as const
  const actions: BreakActions = {
    preview: async (rest): Promise<BreakPreview> => ({ token: 'T'.repeat(64), from: rest.from, back: rest.back, days: daysBetween(rest.from, rest.back), daysToRace: daysBetween(rest.back, fixture.race.date),
      return: 'ReducedWeek', rebuilt: false, canMoveRace: !rest.id, clearsChanges: true, suggestedGoal: '00:26:10', before, after: { ...before, feasibility: 'Ambitious', returnWeekKm: 15.5, firstLongRunKm: 6.5 } }),
    save: async (rest) => keep([{ id: rest.id ?? 'break-1', from: rest.from, back: rest.back, reason: rest.reason, activity: rest.activity, days: rest.days ?? null, return: 'ReducedWeek', welcomedBack: null, enteredOn: rest.from < today ? today : null }]),
    cancel: async () => keep([]),
    welcomeBack: async () => keep(breaks.map((b) => ({ ...b, welcomedBack: today }))),
  }
  const current = { ...fixture, breaks }
  return (
    <main className="page">
      <h1>Your training</h1>
      <BreakCard plan={current} today={today} units="km" actions={actions} />
      <h2>Your plan</h2>
      <ChangePlan plan={current} today={today} units="km" breaks={actions} life={{ preview: async () => { throw new Error('unused') }, apply: async () => {}, restore: async () => {} }} />
    </main>
  )
}
createRoot(document.getElementById('root')!).render(<PlanABreak />)
