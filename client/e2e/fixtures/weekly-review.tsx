import './app-styles'
import { createRoot } from 'react-dom/client'
import { PlanAdjustment } from '../../src/features/coaching/PlanAdjustment'
import { PrivacyPolicy } from '../../src/features/privacy/Privacy'
import type { CoachingProposal } from '../../src/lib/types'
import { planFixture } from './goal-card-plan'

type Note = NonNullable<CoachingProposal['proposed']['coaching']>[number]

/** The real review card and privacy notice with synthetic training. Excluded from dist. ?show= picks the call, or the notice. */
const show = new URLSearchParams(location.search).get('show') ?? 'distance'
const [reviewed, target] = [planFixture.weeks[0]!, planFixture.weeks[1]!]
const base: Note = { weekStart: target.startDate, verdict: 'Thriving', holdVolume: false, doseStep: 0, cutbackNow: false, fitness: null, paceFactor: 1, reasons: ['FeltEasierThanPlanned'] }
const notes: Record<string, Note> = {
  distance: { ...base, weeklyKm: 42, durability: 'Building', reasons: ['FeltEasierThanPlanned', 'OneDemandAtATime', 'TimeTrialNext'] },
  longrun: { ...base, longRun: 'Progression', durability: 'Durable', reasons: ['LighterWeekDone', 'OneDemandAtATime'] },
  restart: { ...base, verdict: 'Struggling', holdVolume: true, doseStep: -1, weeklyKm: 24, durability: 'Fading', reasons: ['MissedVolume'] },
}
const note = notes[show] ?? base
const proposal = {
  token: 'A'.repeat(64), hasChanges: true, canApply: true, aiTips: true, proposed: { plan: planFixture, coaching: [note] },
  review: {
    reviewedWeek: reviewed.startDate, targetWeek: target.startDate, runsPlanned: 4, runsCompleted: 4, skipped: 0, missingCheckIns: 0, substitutions: 0,
    plannedKm: 40, reportedKm: 40, unknownDistances: 0, recovery: 'Ready', recoveryFromCheckIn: false, durability: note.durability,
  },
} as unknown as CoachingProposal

createRoot(document.getElementById('root')!).render(
  <main className="home home-simple" style={{ padding: '1rem' }}>
    {show === 'privacy' ? <PrivacyPolicy /> : (
      <PlanAdjustment current={planFixture} units="km" initial={proposal} actions={{ review: async () => proposal, apply: async () => undefined, focus: async () => ({ tip: 'Let one part of training get harder at a time. Keep the rest steady.', assisted: true }) }} />
    )}
  </main>)
