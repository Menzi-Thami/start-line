import type { Units } from '../../lib/format'
import type { PlanEffort } from '../../lib/types'
import { bareDistance } from './level-words'
import './levels.css'

const ROWS: readonly { key: keyof PlanEffort; label: string }[] = [
  { key: 'longestRunKm', label: 'Longest run' },
  { key: 'everydayKm', label: 'Everyday runs' },
  { key: 'recoveryKm', label: 'Recovery runs' },
  { key: 'tempoKm', label: 'Tempo runs' },
  { key: 'intervalsKm', label: 'Intervals' },
  { key: 'hardDays', label: 'Hard days a week' },
  { key: 'biggestWeekKm', label: 'Biggest week' },
]

export interface EffortColumn {
  title: string
  effort: PlanEffort
  /** The column the runner has picked, set apart by weight and its background. */
  chosen?: boolean
}

/** Plans side by side, by the longest of each kind of run in them. A kind of run none of them has is left out. */
export function EffortTable({ columns, units }: { columns: readonly EffortColumn[]; units: Units }) {
  const cell = (effort: PlanEffort, key: keyof PlanEffort) => {
    const value = effort[key]
    if (value === 0 && key === 'hardDays') return 'None'
    if (value == null) return <><span aria-hidden="true">–</span><span className="visually-hidden">None</span></>
    return key === 'hardDays' ? value : bareDistance(value, units)
  }
  return (
    <table className="effort-table">
      <caption>Distances in {units === 'mi' ? 'miles' : 'kilometres'}, the longest of each</caption>
      <thead>
        <tr>
          <th scope="col"><span className="visually-hidden">Kind of run</span></th>
          {columns.map((c) => <th scope="col" key={c.title} data-chosen={c.chosen || undefined}>{c.title}</th>)}
        </tr>
      </thead>
      <tbody>
        {ROWS.filter((row) => columns.some((c) => c.effort[row.key] != null)).map((row) => (
          <tr key={row.key}>
            <th scope="row">{row.label}</th>
            {columns.map((c) => <td key={c.title} data-chosen={c.chosen || undefined}>{cell(c.effort, row.key)}</td>)}
          </tr>
        ))}
      </tbody>
    </table>
  )
}
