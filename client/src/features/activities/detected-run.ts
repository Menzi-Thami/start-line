import { formatDistance, formatPace, type Units } from '../../lib/format'
import type { DetectedRun } from '../../lib/types'
import type { RunFamily } from '../shared/run-type'

type Known = Exclude<DetectedRun['type'], 'Unclear'>

const DETECTED: Record<Known, { family: RunFamily; label: string }> = {
  Easy: { family: 'easy', label: 'Easy' },
  LongRun: { family: 'long', label: 'Long run' },
  Steady: { family: 'tempo', label: 'Steady' },
  Tempo: { family: 'tempo', label: 'Tempo' },
  Intervals: { family: 'speed', label: 'Intervals' },
  TimeTrial: { family: 'race', label: 'Hard effort' },
}

/** What the API's rules say the run was, in a word or two. Null when they couldn't tell. */
export function detectedType(run: DetectedRun | null | undefined) {
  return run && run.type !== 'Unclear' ? DETECTED[run.type] : null
}

/** One plain line for the run's page. */
export function detectedLine(run: DetectedRun, units: Units): string {
  const pace = run.workPaceSecondsPerKm == null ? '' : ` at ${formatPace(run.workPaceSecondsPerKm, units)}`
  const work = `${formatDistance(run.workKm, units)}${pace}`
  switch (run.type) {
    case 'Intervals': return `Looks like intervals: ${run.workParts} faster parts, ${work}.`
    case 'Tempo': return run.workParts > 1 ? `Looks like tempo work: ${run.workParts} blocks, ${work}.` : `Looks like a tempo run: ${work}.`
    case 'TimeTrial': return `Looks like a hard, continuous effort: ${work}.`
    case 'Steady': return 'Looks like a steady run, quicker than your usual easy pace.'
    case 'LongRun': return 'Looks like a long run.'
    case 'Easy': return 'Looks like an easy run.'
    case 'Unclear': return 'There isn’t enough to go on yet to say what kind of run this was.'
  }
}
