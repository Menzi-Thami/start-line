import { addDays } from '../../lib/format'
import type { ActivitySummary, Session, TrainingPlan } from '../../lib/types'
import { KEY_SESSIONS, mondayOf } from '../dashboard/dashboard-math'
import { completedViaStrava } from '../coaching/strava-completion'
import { promptWasDismissed, ratingWasDismissed } from '../coaching/rating-dismissal'
import type { SessionCoach } from '../coaching/useCheckIns'
import { breakToday, daysBetween } from '../plan/break-math'
import { runsAs, wasMatched } from '../plan/plan-math'

/** The one thing worth asking about the days gone by. */
export type CatchUp =
  /** A run was recorded on its own day, but the runner hasn't said how it went. */
  | { kind: 'ran'; session: Session; run: ActivitySummary }
  /** A recorded run without a planned one looks like a planned run from another day. */
  | { kind: 'match'; session: Session; run: ActivitySummary }
  /** Nothing for a week, since the last run or the last break: another break, or runs that never arrived. */
  | { kind: 'quiet'; last: string; from: string; days: number }
  /** A long run or quality session from earlier this week, with no run at all. */
  | { kind: 'missed'; session: Session }

const RATE_WITHIN_DAYS = 3
/** The app only suggests a day this close, from the last six days so a weekday can only mean one. By hand it can be up to MATCH_BY_HAND_DAYS away. */
const SUGGEST_WITHIN_DAYS = 3
const SUGGEST_FROM_DAYS = 6
export const MATCH_BY_HAND_DAYS = 6
const QUIET_DAYS = 7
const QUIET_RUNS = 2
const SHORTEST_KM = 1
const SHORTEST_SECONDS = 600
const LEAST_SHARE = 0.6
const MOST_SHARE = 1.5

/** What a "no" is remembered under. */
export const promptKey = (value: CatchUp | Pick<CatchUp & { kind: 'ran' }, 'kind' | 'session'>) =>
  value.kind === 'match' ? `match.${value.run.id}` : value.kind === 'quiet' ? `quiet.${value.last}` : `${value.kind}.${value.session.date}.${value.session.type}`

const isRun = (session: Session) => session.type !== 'Strength' && session.type !== 'Race'
const plannedOn = (plan: TrainingPlan, date: string) => plan.weeks.flatMap(week => week.sessions).filter(session => session.type !== 'Strength' && session.date === date)

/** Whether a run counts as training, not a watch started by mistake. */
const isMeaningful = (run: ActivitySummary) => run.kind !== 'Other' && (run.distanceKm >= SHORTEST_KM || run.movingSeconds >= SHORTEST_SECONDS)

/** A run set for another day waits there, and only leaves its memory here. One put on this day instead is really here. */
const isElsewhere = (plan: TrainingPlan, session: Session) => !!plan.adjustments?.some(change => change.movedFrom === session.date && change.originalType === session.type)
  && !plan.adjustments.some(change => change.date === session.date && !!change.movedFrom && runsAs(change) === session.type)

const ownEntries = (coach: SessionCoach) => (coach.entries ?? []).filter(entry => !entry.isAdditional)

/** Planned runs nobody has answered for, that can still be put on the day they were run. */
function open(plan: TrainingPlan, coach: SessionCoach): Session[] {
  const logged = new Set(ownEntries(coach).map(entry => entry.date))
  return plan.weeks.flatMap(week => week.sessions).filter(session => isRun(session) && session.date <= coach.today && session.date < plan.race.date
    && !logged.has(session.date) && !completedViaStrava(session, coach) && !isElsewhere(plan, session) && !wasMatched(plan, session))
}

/** Recorded runs that belong to nothing yet, on a day without a logged run. */
function loose(plan: TrainingPlan, runs: readonly ActivitySummary[], coach: SessionCoach): ActivitySummary[] {
  const linked = new Set((coach.entries ?? []).map(entry => entry.activityId).filter(Boolean))
  const logged = new Set(ownEntries(coach).map(entry => entry.date))
  const first = plan.weeks[0]?.startDate ?? plan.startDate
  return runs.filter(run => isMeaningful(run) && !linked.has(run.id) && !logged.has(run.localDate)
    && run.localDate >= first && run.localDate <= coach.today && run.localDate < plan.race.date)
}

/** The runs from other days this planned run could have been, nearest day first. A day with its own run keeps that one. */
export function runsFromOtherDays(plan: TrainingPlan, session: Session, runs: readonly ActivitySummary[], coach: SessionCoach): ActivitySummary[] {
  if (!open(plan, coach).includes(session)) return []
  const apart = (run: ActivitySummary) => Math.abs(daysBetween(session.date, run.localDate))
  return loose(plan, runs, coach)
    .filter(run => apart(run) <= MATCH_BY_HAND_DAYS && plannedOn(plan, run.localDate).length === 0)
    .sort((a, b) => apart(a) - apart(b) || a.localDate.localeCompare(b.localDate))
}

function bestMatch(plan: TrainingPlan, runs: readonly ActivitySummary[], coach: SessionCoach): CatchUp | null {
  const ran = new Set(runs.filter(isMeaningful).map(run => run.localDate))
  const first = addDays(coach.today, -SUGGEST_FROM_DAYS)
  const sessions = open(plan, coach).filter(session => session.date >= first && session.distanceKm > 0 && !ran.has(session.date))
  const found = loose(plan, runs, coach)
    .filter(run => run.localDate >= first && plannedOn(plan, run.localDate).length === 0
      && runs.filter(other => other.localDate === run.localDate && isMeaningful(other)).length === 1 && !promptWasDismissed(`match.${run.id}`))
    .flatMap(run => sessions.map(session => ({ run, session, share: run.distanceKm / session.distanceKm, apart: Math.abs(daysBetween(session.date, run.localDate)) })))
    .filter(pair => pair.apart <= SUGGEST_WITHIN_DAYS && pair.share >= LEAST_SHARE && pair.share <= MOST_SHARE)
    .sort((a, b) => Math.abs(a.share - 1) - Math.abs(b.share - 1) || a.apart - b.apart)[0]
  return found ? { kind: 'match', session: found.session, run: found.run } : null
}

/**
 * What to ask on Home about the days gone by: at most one thing, and nothing at all when the plan already knows. A missing
 * run is only spoken of once everything has been read since the app was opened, or it might just not have arrived.
 */
export function catchUp(plan: TrainingPlan, runs: readonly ActivitySummary[] | undefined, coach: SessionCoach, connected: boolean): CatchUp | null {
  if (!runs || breakToday(plan, coach.today) || coach.today >= plan.race.date) return null
  const { today } = coach
  const sessions = open(plan, coach).filter(session => session.date < today).sort((a, b) => b.date.localeCompare(a.date))
  // Any run the runner logged that day counts as having run, an extra one too.
  const ranOn = new Set((coach.entries ?? []).filter(entry => entry.status !== 'Skipped').map(entry => entry.date))
  const onDay = (date: string) => runs.filter(run => run.localDate === date && isMeaningful(run))

  // Synced runs count without a tick, but only the runner knows how one felt.
  const unrated = plan.weeks.flatMap(week => week.sessions)
    .filter(session => isRun(session) && session.date < today && session.date >= addDays(today, -RATE_WITHIN_DAYS) && plannedOn(plan, session.date).length === 1
      && !ownEntries(coach).some(entry => entry.date === session.date) && onDay(session.date).length === 1
      && !(coach.entries ?? []).some(entry => entry.activityId === onDay(session.date)[0]!.id)
      && !ratingWasDismissed(plan, session) && !promptWasDismissed(`ran.${session.date}.${session.type}`))
    .sort((a, b) => b.date.localeCompare(a.date))[0]
  if (unrated) return { kind: 'ran', session: unrated, run: onDay(unrated.date)[0]! }

  const match = bestMatch(plan, runs, coach)
  if (match) return match
  if (!connected) return null

  const lastRun = [...runs.filter(isMeaningful).map(run => run.localDate), ...ranOn].filter(date => date <= today).sort().at(-1)
  // Someone who never logs a run isn't missing any: there's just nothing to tell.
  if (!lastRun) return null
  // The days of a break are already spoken for, so the quiet starts again on the day they were back.
  const dayBeforeBack = (plan.breaks ?? []).filter(rest => rest.back <= today).map(rest => addDays(rest.back, -1)).sort().at(-1)
  const last = dayBeforeBack && dayBeforeBack > lastRun ? dayBeforeBack : lastRun
  const unrun = (session: Session) => onDay(session.date).length === 0 && !ranOn.has(session.date)
  const since = sessions.filter(session => session.date > last && unrun(session))
  const days = daysBetween(last, today) - 1
  if (days >= QUIET_DAYS && since.length >= QUIET_RUNS) {
    const quiet: CatchUp = { kind: 'quiet', last, from: since.at(-1)!.date, days }
    return promptWasDismissed(promptKey(quiet)) ? null : quiet
  }

  const missed = sessions.find(session => KEY_SESSIONS.has(session.type) && session.date >= mondayOf(today) && unrun(session)
    && !promptWasDismissed(`missed.${session.date}.${session.type}`))
  return missed ? { kind: 'missed', session: missed } : null
}
