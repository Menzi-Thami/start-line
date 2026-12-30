import { formatDate, formatDistance, inUnits, type Units } from '../../lib/format'
import type { PlanWeek } from '../../lib/types'

/** One week of a previewed plan: its distance now and as it would be, with the new sessions a tap away. */
export function ChangedWeek({ week, before, units }: { week: PlanWeek; before?: PlanWeek; units: Units }) {
  return (
    <details>
      <summary>Week {week.number} · {before && `${formatDistance(before.plannedKm, units)} → `}{formatDistance(week.plannedKm, units)}</summary>
      <ul>
        {week.sessions.map((s) => (
          <li key={s.date + s.type}>
            {formatDate(s.date)} · {s.title}{s.distanceKm > 0 && ` · ${formatDistance(s.distanceKm, units)}`}
            {s.type === 'LongRunRacePace' && <p className="field-help">{inUnits(s.detail, units)}</p>}
          </li>
        ))}
      </ul>
    </details>
  )
}
