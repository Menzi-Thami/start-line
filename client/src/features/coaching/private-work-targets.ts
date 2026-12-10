import type { Session, SessionStep } from '../../lib/types'

/** Only measured private quality work can confirm targets for automatic intensity changes. */
export function hasPrivateWorkTargets(session: Session): boolean {
  if (!session.prescriptionId || session.targetRpe == null || session.targetRpe < 6 || session.targetRpe > 8
    || !['Intervals', 'Tempo', 'CruiseIntervals', 'Fartlek', 'ProgressionRun'].includes(session.type)) return false
  const zones = new Set<string>()
  const inspect = (steps: readonly SessionStep[]) => {
    for (const step of steps) {
      if (step.kind === 'Repeat') inspect(step.steps)
      else if (step.kind === 'Run' && (step.zone === 'Tempo' || step.zone === 'Interval')
        && step.fastestSecondsPerKm != null && step.slowestSecondsPerKm != null) zones.add(step.zone)
    }
  }
  inspect(session.steps ?? [])
  return zones.size === 1
}
