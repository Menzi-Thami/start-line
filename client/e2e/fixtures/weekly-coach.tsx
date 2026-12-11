import './app-styles'
import { useState } from 'react'
import { createRoot } from 'react-dom/client'
import { PersonalCoachCard } from '../../src/features/personal-coach/PersonalCoachCard'
import type { PersonalCoach } from '../../src/lib/types'

/** Real card and production styles, with synthetic, already-projected API data only. Excluded from dist. */
export function Fixture() {
  const [scenario, setScenario] = useState('partial')
  const [kept, setKept] = useState(false)
  const coach: PersonalCoach = { changes: [], latest: {
    weekStart: '2026-10-12', verdict: 'Hold', flags: [], wins: [], easeSignals: [], change: { kind: 'None', summary: '' }, timeTrial: null,
    signals: { plannedKm: 12, doneKm: 23.4, runsDone: 0, runsMatched: 0, runsPlanned: 1, sleepHours: null, restingHeartRateChange: null },
    evidenceNotes: ['This plan covers only part of the reviewed week, from Sun 18 Oct. Earlier Garmin runs count in the weekly total, outside this plan’s session count.'],
  } }
  if (scenario === 'missing') coach.latest = { ...coach.latest!, evidenceNotes: ['A Garmin recording has heart-rate or pace data without a usable distance. The recorded distance total may be incomplete.'] }
  if (scenario === 'guide') coach.latest = { ...coach.latest!, evidenceNotes: [],
    flags: ['Easy long run (Sun 18 Oct): 35% of recorded time above an estimated 155 bpm easy-effort guide.'],
    signals: { ...coach.latest!.signals, runsDone: 1, runsMatched: 1, doneKm: 12 },
  }
  if (scenario === 'partial-run') coach.latest = { ...coach.latest!, evidenceNotes: ['Easy long run (Sun 18 Oct): Garmin recorded 5 km of 12 km scheduled.'],
    signals: { ...coach.latest!.signals, runsMatched: 1, doneKm: 5 },
  }
  if (scenario === 'hard' || scenario === 'stale') coach.latest = { ...coach.latest!, evidenceNotes: [],
    flags: ['Effort on Tue 13 Oct: Tempo reps felt 9/10 against 6/10 planned. Keep the current work paces.'],
    wins: ['Tempo reps: work pace held for 24 of 24 min.'],
    signals: { ...coach.latest!.signals, plannedKm: 24, doneKm: 24, runsPlanned: 3, runsMatched: 3, runsDone: 3 },
  }
  if (scenario === 'stale') coach.suggestion = { weekStart: '2026-10-12', forWeek: '2026-10-19', kind: 'Paces',
    status: kept ? 'Declined' : 'NeedsReview',
    summary: 'Your effort or pain feedback no longer supports faster paces. Keep your current paces and review the next coach suggestion.',
  }
  return <main style={{ maxWidth: 760, margin: '0 auto', padding: 16 }}>
    <h1>Weekly coach review</h1><PersonalCoachCard coach={coach} onAnswer={async (_week, accept) => { if (accept) throw new Error('Synthetic suggestion needs review'); setKept(true) }} />
    <button onClick={() => setScenario('partial')}>Partial plan week</button>
    <button onClick={() => setScenario('missing')}>Missing distance</button>
    <button onClick={() => setScenario('guide')}>Effort guide</button>
    <button onClick={() => setScenario('partial-run')}>Partial recorded run</button>
    <button onClick={() => setScenario('hard')}>On pace, high effort</button>
    <button onClick={() => { setKept(false); setScenario('stale') }}>Older pace suggestion</button>
  </main>
}
createRoot(document.getElementById('root')!).render(<Fixture />)
