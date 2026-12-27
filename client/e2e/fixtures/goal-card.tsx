import './app-styles'
import { createRoot } from 'react-dom/client'
import { GoalCard } from '../../src/features/runner-home/GoalCard'
import { planFixture } from './goal-card-plan'
import type { GoalReview, TrainingPlan } from '../../src/lib/types'

/** Real card and production styles, with two synthetic plans. Excluded from dist. ?slower=1 shows the other direction. */
const slower = new URLSearchParams(location.search).has('slower')
const shift = slower ? 14 : -14
const current: TrainingPlan = { ...planFixture, goalTime: '02:00:00', outlook: {
  verdict: slower ? 'AtRisk' : 'AheadOfGoal', reasons: [], fitnessToday: null, suggestedGoal: slower ? '02:05:00' : '01:55:00',
  summary: slower
    ? '2:00:00 is unlikely on this plan. 2:05:00 is a more realistic goal. Your plan keeps your goal until you change it.'
    : 'You look fitter than 2:00:00 asks for. Around 1:55:00 looks achievable: aim for it if you’d like the plan to ask more of you.',
} }
const proposed: TrainingPlan = { ...current, paces: current.paces.map(p => ({ ...p, fastestSecondsPerKm: p.fastestSecondsPerKm + shift, slowestSecondsPerKm: p.slowestSecondsPerKm + shift })) }
const review: GoalReview = { currentGoal: '02:00:00', suggestedGoal: current.outlook!.suggestedGoal, token: 'preview', current, proposed }

createRoot(document.getElementById('root')!).render(
  <main className="home home-simple" style={{ padding: '1rem' }}>
    <GoalCard review={review} today={current.weeks[0]!.startDate} units="km" onAccept={async () => { throw new Error('Your running or plan has changed. Review your goal again before updating it.') }} onKeep={async () => undefined} />
  </main>)
