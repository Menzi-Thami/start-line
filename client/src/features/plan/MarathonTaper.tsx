import { formatDate, formatDistance, formatDuration, formatPace, type Units } from '../../lib/format'
import type { TrainingPlan } from '../../lib/types'

/** Read the written schedule, including moves and private prescriptions, without changing it. */
export function MarathonTaper({ plan, units }: { plan: TrainingPlan; units: Units }) {
  if (plan.category !== 'Marathon') return null
  const weeks = plan.weeks.filter(w => w.startDate <= plan.race.date).map(w => {
    const runs = w.sessions.filter(s => s.date < plan.race.date && s.type !== 'Race' && s.type !== 'Strength')
    return { start: w.startDate, runs, km: runs.reduce((sum, s) => sum + s.distanceKm, 0) }
  })
  const last = weeks.at(-1)
  if (!last || Date.parse(plan.race.date) - Date.parse(last.start) >= 7 * 86400000) return null
  const final = weeks.slice(-3)
  const build = weeks.slice(0, -3)
  const peak = Math.max(0, ...build.map(w => w.km))
  const longest = weeks.flatMap(w => w.runs).filter(s => s.type.startsWith('LongRun'))
    .sort((a, b) => b.distanceKm - a.distanceKm || b.date.localeCompare(a.date))[0]
  const pace = longest?.targetPace ?? plan.paces.find(p => p.zone === 'LongRun')
  const minutes = pace && longest ? Math.round(longest.distanceKm * (pace.fastestSecondsPerKm + pace.slowestSecondsPerKm) / 120) : 0
  const prior = build.at(-1)
  const complete = prior && prior.start >= plan.startDate && prior.km > 0 &&
    [prior, ...final].every((w, i) => Date.parse(last.start) - Date.parse(w.start) === (3 - i) * 604800000)
  const declining = complete && final.every((w, i) => w.km < (final[i - 1] ?? prior).km)
  return <details className="disclosure">
    <summary>Marathon long run and taper</summary>
    <p>Goal pace · {formatPace(plan.goalPaceSecondsPerKm, units)}</p>
    {longest && <p>Longest scheduled run · {formatDistance(longest.distanceKm, units)} on {formatDate(longest.date)}
      {minutes > 0 && <> · about {formatDuration(minutes * 60)} at your midpoint training pace</>}</p>}
    {peak > 0 && <p>Peak before the final three weeks · {formatDistance(peak, units)}</p>}
    <p>{declining ? 'Your running distance drops each week for three weeks.' : complete
      ? 'Your distance doesn’t drop every week. Review any moved runs before adding more.'
      : 'There aren’t enough full weeks to check a three-week taper.'}</p>
    <ul>{final.map(w => <li key={w.start}>{w === last ? 'Race week' : formatDate(w.start)} · {formatDistance(w.km, units)}
      {peak > 0 && <> · {Math.round(100 * w.km / peak)}% of peak</>}</li>)}</ul>
    <p>Training distance excludes the race and strength sessions.</p>
  </details>
}
