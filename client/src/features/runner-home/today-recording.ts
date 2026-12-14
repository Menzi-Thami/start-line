import type { ActivitySummary, Session } from '../../lib/types'
import type { SessionCoach } from '../coaching/useCheckIns'
import { syncedFor } from '../coaching/strava-completion'

/** Live server matches may sit beside a plain Done; no imported association or measurements are saved. */
export function recordingForToday(session: Session, coach: SessionCoach | undefined, runs: readonly ActivitySummary[], now = Date.now()): ActivitySummary | null {
  const own = coach?.get(session)
  if (own?.status === 'Skipped') return null
  const available = (run: ActivitySummary) => run.source.kind !== 'Strava' || !run.source.cachedUntil || Date.parse(run.source.cachedUntil) > now
  if (own?.activityId) return runs.find(run => run.id === own.activityId && available(run)) ?? null
  const additional = new Set(coach?.entries?.filter(entry => entry.isAdditional && entry.activityId).map(entry => entry.activityId))
  if (own) {
    if (own.status !== 'Done' || own.distanceKm != null || own.duration || own.distanceUnreported || own.actualSessionType) return null
    const match = coach?.synced?.(session)
    if (!match || !['Completed', 'Recorded'].includes(match.state) || additional.has(match.activityId)
      || match.cachedUntil && Date.parse(match.cachedUntil) <= now) return null
    return runs.find(run => run.id === match.activityId && run.source.kind === 'Strava' && run.kind !== 'Other' && available(run)) ?? null
  }
  const id = syncedFor(session, coach)?.activityId
  if (id) return runs.find(run => run.id === id && available(run)) ?? null
  const matches = runs.filter(run => run.source.kind === 'Upload' && run.kind !== 'Other' && run.localDate === session.date && run.plannedSessionType === session.type && !additional.has(run.id))
  return matches.length === 1 ? matches[0]! : null
}
