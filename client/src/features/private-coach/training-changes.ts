import { formatPaceRange, type Units } from '../../lib/format'
import type { TrainingPlan } from '../../lib/types'

type Workout = TrainingPlan['weeks'][number]['sessions'][number]
type Band = { zone: string; fastestSecondsPerKm: number; slowestSecondsPerKm: number }

export function bands(steps: Workout['steps']): Band[] {
  const result: Band[] = []
  for (const step of steps) {
    const { fastestSecondsPerKm, slowestSecondsPerKm } = step
    if ((step.zone === 'Race' || step.zone === 'Tempo' || step.zone === 'Interval') && fastestSecondsPerKm != null && slowestSecondsPerKm != null)
      result.push({ zone: step.zone, fastestSecondsPerKm, slowestSecondsPerKm })
    if (step.steps?.length) result.push(...bands(step.steps))
  }
  return result
}

export function trainingChanges(before: TrainingPlan, after: TrainingPlan, units: Units) {
  const all = (plan: TrainingPlan) => plan.weeks.flatMap(w => w.sessions)
  const key = (run: Workout) => run.prescriptionId ?? run.date + run.type
  const old = new Map(all(before).map(run => [key(run), run]))
  const label = (list: Band[]) => [...new Set(list.map(b =>
    (list.some(other => other.zone !== b.zone) ? b.zone + ' ' : '') + formatPaceRange(b.fastestSecondsPerKm, b.slowestSecondsPerKm, units)))].join(', ')
  const changed = all(after).flatMap(run => {
    const previous = old.get(key(run))
    if (!previous || run.type === 'Strength') return []
    const from = bands(previous.steps)
    const to = bands(run.steps)
    if (!to.length || !from.length || JSON.stringify(from) === JSON.stringify(to)) return []
    return [{ id: key(run), date: run.date, title: run.title, from: label(from), to: label(to) }]
  }).sort((a, b) => a.date.localeCompare(b.date))
  const race = (plan: TrainingPlan) => label(plan.paces.filter(p => p.zone === 'Race'))
  return { changed, from: race(before), to: race(after) }
}

export type Update = { previous: number; target: number; report?: ReturnType<typeof trainingChanges> }
