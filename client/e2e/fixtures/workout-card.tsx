import './app-styles'
import '../../src/features/plan/plan-journey.css'
import { createRoot } from 'react-dom/client'
import { AuthContext, accountsOff } from '../../src/app/auth-context'
import DaySummary from '../../src/features/plan/DaySummary'
import { PlanView } from '../../src/features/plan/PlanView'
import type { ActivitySummary, SessionStep, TrainingPlan } from '../../src/lib/types'
import base from '../../src/test/fixtures/plan-5k.json'
import activity from '../../src/test/fixtures/activity-long-run.json'

// Synthetic only: the handover's 3 × 6 min tempo on an upcoming day, and hill repeats on a day with a recorded run.
const params = new URLSearchParams(location.search)
const units = params.get('units') === 'mi' ? 'mi' : 'km'
const none = { distanceKm: null, durationSeconds: null, zone: null, fastestSecondsPerKm: null, slowestSecondsPerKm: null, effort: null, times: 1, steps: [] }
const easy = { zone: 'Easy' as const, fastestSecondsPerKm: 375, slowestSecondsPerKm: 415 }
const tempo: SessionStep[] = [
  { ...none, ...easy, kind: 'WarmUp', distanceKm: 2 },
  { ...none, kind: 'Repeat', times: 3, steps: [
    { ...none, kind: 'Run', zone: 'Tempo', durationSeconds: 360, fastestSecondsPerKm: 300, slowestSecondsPerKm: 315 },
    { ...none, ...easy, kind: 'Recover', durationSeconds: 120, effort: 'Easy jog' },
  ] },
  { ...none, ...easy, kind: 'CoolDown', distanceKm: 3.576 },
]
const hills: SessionStep[] = [
  { ...none, ...easy, kind: 'WarmUp', distanceKm: 2 },
  { ...none, kind: 'Repeat', times: 6, steps: [
    { ...none, kind: 'Run', zone: 'Interval', durationSeconds: 60, fastestSecondsPerKm: 270, slowestSecondsPerKm: 285, effort: 'Uphill, hard but controlled' },
    { ...none, kind: 'Recover', effort: 'Jog back down' },
  ] },
  { ...none, ...easy, kind: 'CoolDown', distanceKm: 1.5 },
]
const plan = { ...base, weeks: base.weeks.map(week => ({ ...week, sessions: week.sessions.map(session =>
  session.date === '2026-10-20' ? { ...session, type: 'Tempo', title: '3 × 6 min Tempo', zone: 'Tempo', distanceKm: 10, targetRpe: 7,
    detail: 'Warm up 2 km easy, then 3 × 6 min at tempo pace with 2 min easy jog between, then cool down. Controlled threshold, never all-out.',
    purpose: 'Raises the pace you can hold before tiring.', steps: tempo }
    : session.date === '2026-10-13' ? { ...session, steps: hills } : session) })) } as unknown as TrainingPlan
const run = { ...activity, id: 'qa-run', localDate: '2026-10-13', source: { kind: 'Strava' } } as unknown as ActivitySummary
const view = params.get('view') ?? 'upcoming'
const date = view === 'completed' ? '2026-10-13' : '2026-10-20'

createRoot(document.getElementById('root')!).render(<AuthContext.Provider value={accountsOff}>
  <div style={{ maxWidth: 1200, margin: '0 auto', padding: 16 }}>
    {view === 'week'
      ? <PlanView plan={plan} today="2026-10-18" units={units} shareUrl="https://example.test" runs={[run]} />
      : <div className="plan"><DaySummary dedicated id="qa-day" date={date} today="2026-10-18" plan={plan} units={units} done={new Set()} onDoneChange={() => {}} runs={[run]}
          canCompleteRuns onOpenRun={() => {}} onClose={() => {}} savedPlanId={view === 'upcoming' ? 'synthetic-plan' : null} /></div>}
  </div>
</AuthContext.Provider>)
