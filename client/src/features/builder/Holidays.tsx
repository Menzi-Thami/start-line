import { useId } from 'react'
import { addDays } from '../../lib/format'
import { ACTIVITIES } from '../plan/break-math'
import { FieldError } from './controls'
import { MAX_HOLIDAYS, type HolidayDraft } from './holiday-rules'
import '../plan/plan-break.css'

const CHOICES = ACTIVITIES.filter((a) => a.value !== 'Flexible')

/** Holidays the runner already knows about, so the plan is written around them from the start. Optional. */
export function Holidays({ holidays, today, raceDate, onChange, error }: { holidays: HolidayDraft[]; today: string; raceDate: string | null; onChange: (next: HolidayDraft[]) => void; error?: string }) {
  const id = useId()
  const change = (index: number, part: Partial<HolidayDraft>) => onChange(holidays.map((h, i) => (i === index ? { ...h, ...part } : h)))
  return (
    <fieldset className="field" style={{ border: 0, padding: 0 }}>
      <legend className="field-label">Any holidays before your race?</legend>
      <p className="field-help">Optional. Your easier weeks fall around them, and nothing you skip counts as missed.</p>
      {holidays.map((h, i) => {
        const name = holidays.length > 1 ? ` (holiday ${i + 1})` : ''
        return (
          <div className="holiday-row" key={i}>
            <div className="life-happens-dates">
              <div className="field">
                <label className="field-label" htmlFor={`${id}-${i}-from`}>First day away{name}</label>
                <input id={`${id}-${i}-from`} type="date" className="input" min={today} max={raceDate ? addDays(raceDate, -1) : undefined} value={h.from} onChange={(e) => change(i, { from: e.target.value })} />
              </div>
              <div className="field">
                <label className="field-label" htmlFor={`${id}-${i}-back`}>Back to training on{name}</label>
                <input id={`${id}-${i}-back`} type="date" className="input" min={addDays(h.from || today, 1)} max={raceDate ?? undefined} value={h.back} onChange={(e) => change(i, { back: e.target.value })} />
              </div>
              <div className="field">
                <label className="field-label" htmlFor={`${id}-${i}-activity`}>While you’re away{name}</label>
                <select id={`${id}-${i}-activity`} className="input" value={h.activity} onChange={(e) => change(i, { activity: e.target.value as HolidayDraft['activity'] })}>
                  {CHOICES.map((a) => <option key={a.value} value={a.value}>{a.label}</option>)}
                </select>
              </div>
            </div>
            <button type="button" className="link-button" onClick={() => onChange(holidays.filter((_, n) => n !== i))}>Remove{name || ' holiday'}</button>
          </div>
        )
      })}
      {holidays.length < MAX_HOLIDAYS && (
        <button type="button" className="button button-quiet" onClick={() => onChange([...holidays, { from: '', back: '', activity: 'Rest' }])}>{holidays.length ? 'Add another holiday' : 'Add a holiday'}</button>
      )}
      <FieldError id={`${id}-error`} message={error} />
    </fieldset>
  )
}
