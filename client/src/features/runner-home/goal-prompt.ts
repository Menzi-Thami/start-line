import { formatPaceRange, formatDistance, parseTimeSpan, type Units } from '../../lib/format'
import type { TrainingPlan } from '../../lib/types'

/** Whether to ask the server for a goal review. It holds the evidence rules; this only saves a call when nothing is suggested. */
export function mayOfferGoal(plan: TrainingPlan, today: string): boolean {
  const suggested = plan.outlook?.suggestedGoal
  if (plan.isPrivate || plan.race.date <= today || !suggested) return false
  const [next, now] = [parseTimeSpan(suggested), parseTimeSpan(plan.goalTime)]
  if (next === null || now === null) return false
  // A rebuilt plan asks about its own slower goal in Plan.
  return plan.replan ? next < now : next !== now
}

const PACES = [['Race', 'Race pace'], ['Tempo', 'Threshold pace']] as const

/** What the new goal changes from today on, from the two real plans. Only differences the runner would notice are listed. */
export function goalChanges(current: TrainingPlan, proposed: TrainingPlan, today: string, units: Units): string[] {
  const biggest = (plan: TrainingPlan) => Math.max(0, ...plan.weeks.filter(w => w.startDate >= today && w.phase !== 'RaceWeek').map(w => w.plannedKm))
  const changes = PACES.flatMap(([zone, name]) => {
    const pace = (plan: TrainingPlan) => {
      const found = plan.paces.find(p => p.zone === zone)
      return found && formatPaceRange(found.fastestSecondsPerKm, found.slowestSecondsPerKm, units)
    }
    const [from, to] = [pace(current), pace(proposed)]
    return from && to && from !== to ? [`${name}: ${from} → ${to}`] : []
  })
  const [from, to] = [formatDistance(biggest(current), units), formatDistance(biggest(proposed), units)]
  return [...changes, from === to ? `Biggest week stays at ${from}` : `Biggest week: ${from} → ${to}`]
}
