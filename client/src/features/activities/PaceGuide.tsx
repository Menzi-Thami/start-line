import { useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import { formatDate, formatDuration, formatPace, formatPaceRange, type Units } from '../../lib/format'
import type { ActivitySummary, PersonalBest } from '../../lib/types'
import { distances, guide, parseResult, recentResults } from './pace-guide'

interface Props {
  units: Units
  today: string
  runs?: ActivitySummary[]
  revision: number
}

export function PaceGuide(props: Props) {
  const [open, setOpen] = useState(false)
  return <details className="disclosure pace-guide" onToggle={event => setOpen(event.currentTarget.open)}>
    <summary>Your paces</summary>
    {open && <Results {...props} />}
  </details>
}

function Results({ units, today, runs, revision }: Props) {
  const auth = useAuth()
  const [saved, setSaved] = useState<{ revision: number; owner: typeof auth; bests: PersonalBest[] }>()
  const [choice, setChoice] = useState<string>()
  const [km, setKm] = useState(5)
  const [time, setTime] = useState('')
  useEffect(() => {
    if (!runs?.length) return
    let active = true
    void auth.getToken().then(token => token ? api.me.bests(token) : [])
      .then(bests => { if (active) setSaved({ revision, owner: auth, bests }) })
      .catch(() => { /* Manual entry stays available offline. */ })
    return () => { active = false }
  }, [auth, revision, runs])

  const options = saved?.owner === auth && saved.revision === revision
    ? recentResults(saved.bests.filter(best => runs?.some(run => run.id === best.activityId)), today) : []
  const selected = choice === undefined ? options[0] : options.find(o => o.id === choice)
  const distance = selected?.km ?? km
  const seconds = selected?.seconds ?? parseResult(time)
  const result = guide(distance, seconds)
  const manual = () => setChoice('manual')

  return <div className="calc-tool">
    {options.length > 0 && <label className="field">Recent best
      <select value={selected?.id ?? 'manual'} onChange={event => setChoice(event.target.value)}>
        {options.map(o => <option key={o.id} value={o.id}>{o.name} · {formatDuration(o.seconds)} · {formatDate(o.date)}</option>)}
        <option value="manual">Enter a time</option>
      </select>
    </label>}
    {!selected && <>
      <p className="field-help">Use a recent race or hard time trial.</p>
      <div className="calc-row">
        <label className="field">Distance
          <select value={km} onChange={event => { manual(); setKm(Number(event.target.value)) }}>
            {distances.map(d => <option key={d.km} value={d.km}>{d.name}</option>)}
          </select>
        </label>
        <label className="field">Finish time
          <input type="text" placeholder="25:32" size={9} value={time} maxLength={8}
            onChange={event => { manual(); setTime(event.target.value) }} />
        </label>
      </div>
      <p className="field-help">Use mm:ss or h:mm:ss.</p>
      {time && !result && <p className="field-error">Check the distance and finish time.</p>}
    </>}
    <div className="pace-results" aria-live="polite">
      {result && <>
        <table className="calc-table">
          <caption>Training paces</caption>
          <tbody>
            <tr><th scope="row">Easy</th><td>{formatPaceRange(...result.easy, units)}</td></tr>
            <tr><th scope="row">Tempo</th><td>{formatPaceRange(...result.tempo, units)}</td></tr>
            <tr><th scope="row">800 m–1 km reps</th><td>{formatPace(result.longReps, units)}</td></tr>
            <tr><th scope="row">200–400 m reps</th><td>{formatPace(result.shortReps, units)}</td></tr>
          </tbody>
        </table>
        <table className="calc-table">
          <caption>Estimated race times</caption>
          <tbody>{result.races.map(r => <tr key={r.km}><th scope="row">{r.name}</th><td>{formatDuration(r.seconds)}</td></tr>)}</tbody>
        </table>
        <p className="field-help">Rough estimates from one effort. Longer races depend on endurance. Your plan stays unchanged.</p>
      </>}
    </div>
  </div>
}
