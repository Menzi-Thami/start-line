import { formatDistance, formatPace, formatPaceRange, KM_PER_MILE, type Units } from '../../lib/format'
import { distanceGap } from './race-review'
import type { ActivityKind, Halves, PlannedVsActual } from '../../lib/types'

export const KIND_LABEL: Record<ActivityKind, string> = {
  Run: 'Run',
  TrailRun: 'Trail run',
  TreadmillRun: 'Treadmill run',
  Other: 'Activity',
}

/** "12 s/km", converted to s/mi for runners who think in miles. */
function secondsPer(secondsPerKm: number, units: Units): string {
  const value = Math.round(units === 'mi' ? Math.abs(secondsPerKm) * KM_PER_MILE : Math.abs(secondsPerKm))
  return `${value} s/${units}`
}

function target(plan: PlannedVsActual, units: Units): string | null {
  return plan.targetFastestSecondsPerKm == null || plan.targetSlowestSecondsPerKm == null
    ? null
    : formatPaceRange(plan.targetFastestSecondsPerKm, plan.targetSlowestSecondsPerKm, units)
}

const repLabel = (metres: number) => (metres >= 1000 ? `${Math.round(metres / 100) / 10} km` : `${Math.round(metres)} m`)

/** "14 km at 7:21–8:10/km", "8 km with 3.2 km at 6:08–6:25/km", "9 km with 5 × 1 km at 4:05–4:15/km". */
export function plannedLine(plan: PlannedVsActual, units: Units): string {
  const distance = formatDistance(plan.plannedKm, units)
  const range = target(plan, units)
  if (!range) return distance
  switch (plan.shape) {
    case 'Continuous':
      return `${distance} with ${formatDistance(plan.workKm, units)} at ${range}`
    case 'Reps':
      return plan.repMetres ? `${distance} with ${Math.round((plan.workKm * 1000) / plan.repMetres)} × ${repLabel(plan.repMetres)} at ${range}` : distance
    default:
      return `${distance} at ${range}`
  }
}

export function actualLine(plan: PlannedVsActual, units: Units): string {
  return `${formatDistance(plan.actualKm, units)} at ${formatPace(plan.actualPaceSecondsPerKm, units)}`
}

/** "+1.4 km", "−0.3 km", or "as planned" when it's within 100 m. Taken from the distances shown, so the sum always adds up. */
export function distanceDifference(plan: PlannedVsActual, units: Units): string {
  const gap = distanceGap(plan.actualKm, plan.plannedKm, units)
  return gap === 0 ? 'as planned' : `${gap > 0 ? '+' : '−'}${Math.abs(gap)} ${units}`
}

/** "Second half 12 s/km slower", or a negative split worth noticing. */
export function halvesSummary(halves: Halves, units: Units): string {
  const by = secondsPer(halves.secondHalfSlowerBySecondsPerKm, units)
  switch (halves.verdict) {
    case 'Even':
      return 'Even halves: nicely paced.'
    case 'PositiveSplit':
      return `Second half ${by} slower.`
    case 'NegativeSplit':
      return `Second half ${by} faster: a negative split.`
  }
}
