import type { CheckIn, Session } from '../../lib/types'
import { sessionKey } from './plan-math'

/** A date outside the plan with nothing recorded: neutral, never "outside plan". */
export const NOTHING_PLANNED = 'Nothing planned'

/** A day of an accepted recovery plan, outside the training plan's own dates. */
export interface RecoveryMark {
  title: string
  guidance: string
}

/**
 * What a calendar day is. Rest only exists inside the plan; a date outside it is neutral ("Nothing planned"), unless the
 * runner accepted a recovery plan that covers it (then it's that plan's own day). Only a run recorded there makes it
 * "Outside plan": a day with nothing on it says nothing about the plan.
 */
export function dayStatus(sessions: readonly Session[], done: ReadonlySet<string>, entries: readonly CheckIn[], recorded: boolean, provisional = false, inPlan = true, recovery?: RecoveryMark | null, onBreak = false) {
  const answers = entries.filter(entry => !entry.isAdditional)
  if (answers.some(entry => entry.status === 'CutShort')) return { kind: 'partial', icon: '−', label: sessions.length > 1 ? 'Mixed sessions · cut short' : 'Cut short' }
  if (onBreak && !sessions.length && !recorded) return { kind: 'rest', icon: '○', label: 'On a break' }
  if (answers.some(entry => entry.status === 'Skipped')) return { kind: 'skipped', icon: '–', label: sessions.length > 1 ? 'Mixed sessions · includes skipped workout' : 'Skipped' }
  if (provisional) return { kind: 'recorded', icon: '↗', label: 'Recorded via Strava · provisional' }
  if (sessions.length && sessions.every(session => done.has(sessionKey(session)))) return { kind: 'complete', icon: '✓', label: 'Completed' }
  if (!inPlan && !sessions.length && recovery) return { kind: 'recovery', icon: '◌', label: `Recovery: ${recovery.title}`, detail: recovery.guidance }
  if (recorded) return { kind: 'recorded', icon: '↗', label: !inPlan && !sessions.length ? 'Outside plan · activity recorded' : 'Activity recorded' }
  if (!inPlan && !sessions.length) return { kind: 'outside', icon: '', label: NOTHING_PLANNED }
  if (!sessions.length) return { kind: 'rest', icon: '○', label: 'Rest day' }
  return { kind: 'planned', icon: '•', label: 'Scheduled' }
}
