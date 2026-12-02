import { formatDistance, formatPaceRange, type Units } from '../../lib/format'
import { formatStepDistance, formatStepTime, hasSteps } from '../../lib/session-steps'
import type { PaceZone, Session, SessionStep } from '../../lib/types'
import { ZONES } from './copy'

/** One row of the workout: a stage with how much and how fast. A repeat holds its block once, with its count. */
export interface WorkoutRow {
  kind: SessionStep['kind']
  label: string
  amount: string | null
  pace: string | null
  /** How it should feel, from the plan ("Uphill, hard but controlled"). Never made up here. */
  note: string | null
  times?: number
  rows?: WorkoutRow[]
}

/** One bar of the thin profile chart. Width is its share of the session; height is how hard it is. */
export interface ProfileBar {
  share: number
  intensity: 'easy' | 'steady' | 'work'
}

export interface WorkoutView {
  /** "~10 km" when timed stages make the total an estimate. */
  total: { value: string; label: string } | null
  /** The pace of the work itself, named for its zone ("Tempo pace"), never the whole run's. */
  workPace: { value: string; label: string } | null
  rows: WorkoutRow[]
  profile: { bars: ProfileBar[]; toScale: boolean } | null
  estimated: boolean
}

const EASY_ZONES: ReadonlySet<PaceZone> = new Set(['Recovery', 'Easy', 'LongRun'])

const walk = (steps: readonly SessionStep[]): SessionStep[] => steps.flatMap(step => step.kind === 'Repeat' ? walk(step.steps) : [step])

const usesTime = (steps: readonly SessionStep[]) => walk(steps).some(step => step.durationSeconds != null)

const pace = (step: SessionStep, units: Units) =>
  step.fastestSecondsPerKm != null && step.slowestSecondsPerKm != null ? formatPaceRange(step.fastestSecondsPerKm, step.slowestSecondsPerKm, units) : null

const amount = (step: SessionStep, units: Units) =>
  step.distanceKm != null ? formatStepDistance(step.distanceKm, units) : step.durationSeconds != null ? formatStepTime(step.durationSeconds) : null

/** The step that is the point of the session: the first hard rep, else the first hard stage, else the run itself. */
export function workStep(steps: readonly SessionStep[]): SessionStep | undefined {
  const all = walk(steps).filter(step => step.kind === 'Run')
  return all.find(step => step.zone != null && !EASY_ZONES.has(step.zone)) ?? (all.length === 1 ? all[0] : undefined)
}

/** "~10 km": whole kilometres once a total is only an estimate, so it never looks more exact than it is. */
function estimate(km: number, units: Units): string {
  const value = units === 'mi' ? km / 1.609344 : km
  return `~${value >= 3 ? Math.round(value) : Math.round(value * 10) / 10} ${units}`
}

function stageLabel(step: SessionStep): { label: string; note: string | null } {
  const effort = step.effort?.trim() || null
  switch (step.kind) {
    case 'WarmUp': return { label: 'Warm-up', note: effort }
    case 'CoolDown': return { label: 'Cool-down', note: effort }
    case 'Recover': return { label: effort ?? 'Recover', note: null }
    default: {
      // "Stride: quick and relaxed" reads as a stride, felt quick and relaxed.
      const [head, ...rest] = (effort ?? '').split(':')
      if (rest.length && head && head.length <= 16) return { label: head.trim(), note: rest.join(':').trim() || null }
      return { label: step.zone && !EASY_ZONES.has(step.zone) ? ZONES[step.zone].name : step.zone ? `${ZONES[step.zone].name} pace` : 'Run', note: effort }
    }
  }
}

function repeatLabel(step: SessionStep, session: Session): string {
  const work = step.steps.find(child => child.kind === 'Run')
  if (work?.effort?.toLowerCase().startsWith('stride')) return 'Strides'
  if (session.type === 'Hills') return 'Hill reps'
  if (session.type === 'Fartlek') return 'Fartlek'
  return work?.zone ? `${ZONES[work.zone].name} intervals` : 'Repeats'
}

function row(step: SessionStep, session: Session, units: Units): WorkoutRow {
  if (step.kind === 'Repeat') {
    return { kind: step.kind, label: repeatLabel(step, session), amount: null, pace: null, note: null, times: step.times, rows: step.steps.map(child => row(child, session, units)) }
  }
  const { label, note } = stageLabel(step)
  return { kind: step.kind, label, amount: amount(step, units), pace: pace(step, units), note }
}

function seconds(step: SessionStep): number | null {
  if (step.durationSeconds != null) return step.durationSeconds
  if (step.distanceKm == null || step.fastestSecondsPerKm == null || step.slowestSecondsPerKm == null) return null
  return step.distanceKm * (step.fastestSecondsPerKm + step.slowestSecondsPerKm) / 2
}

function intensity(step: SessionStep): ProfileBar['intensity'] {
  if (step.kind !== 'Run') return 'easy'
  return step.zone != null && EASY_ZONES.has(step.zone) ? 'steady' : step.zone == null ? 'steady' : 'work'
}

function profile(steps: readonly SessionStep[]): WorkoutView['profile'] {
  const flat = steps.flatMap(step => step.kind === 'Repeat' ? Array.from({ length: Math.min(step.times, 30) }, () => walk(step.steps)).flat() : [step])
  if (flat.length < 2) return null
  const times = flat.map(seconds)
  const toScale = times.every(time => time != null && time > 0)
  const total = toScale ? times.reduce<number>((sum, time) => sum + (time ?? 0), 0) : flat.length
  return { toScale, bars: flat.map((step, i) => ({ share: (toScale ? times[i]! : 1) / total, intensity: intensity(step) })) }
}

/**
 * How a session reads on its card: the total, the work pace, its stages once each, and a thin profile. Everything comes
 * from the plan's own steps; a session with none (a plan saved before steps existed) has only its total and zone pace.
 */
export function workoutView(session: Session, units: Units, zonePace?: { fastestSecondsPerKm: number; slowestSecondsPerKm: number }): WorkoutView {
  const steps = session.steps ?? []
  const estimated = usesTime(steps)
  const total = session.distanceKm > 0
    ? { value: estimated ? estimate(session.distanceKm, units) : formatDistance(session.distanceKm, units), label: estimated ? 'Estimated distance' : 'Distance' }
    : null
  const work = workStep(steps)
  const workRange = work ? pace(work, units) : null
  const zone = work?.zone ?? session.zone
  const workPace = workRange && zone
    ? { value: workRange.replace(`/${units}`, ''), label: `${ZONES[zone].name.replace(/ pace$/, '')} pace /${units}` }
    : !steps.length && zonePace && session.zone
      ? { value: formatPaceRange(zonePace.fastestSecondsPerKm, zonePace.slowestSecondsPerKm, units).replace(`/${units}`, ''), label: `${ZONES[session.zone].name.replace(/ pace$/, '')} pace /${units}` }
      : null
  return {
    total,
    workPace,
    estimated,
    rows: hasSteps(steps) ? steps.map(step => row(step, session, units)) : [],
    profile: hasSteps(steps) ? profile(steps) : null,
  }
}
