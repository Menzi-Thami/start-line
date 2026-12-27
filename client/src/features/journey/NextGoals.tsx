import { useEffect, useId, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import { formatDate, formatDistance, formatDuration, parseTimeSpan, type Units } from '../../lib/format'
import type { NextGoal, NextGoals as Goals } from '../../lib/types'
import { FEASIBILITY } from '../plan/goal-words'
import { presetFor, type PlanPreset } from './next-plan'
import './journey.css'

const NAMES = [{ km: 5, name: '5K' }, { km: 10, name: '10K' }, { km: 21.0975, name: 'Half marathon' }, { km: 42.195, name: 'Marathon' }]
const distanceName = (km: number, units: Units) => NAMES.find((d) => Math.abs(d.km - km) < 0.2)?.name ?? formatDistance(km, units)
const keyOf = (goal: NextGoal) => `${goal.distanceKm}|${goal.goal}`

/**
 * What to work towards after a finished race: each goal with how big an ask it is, one recommended, and a plan that
 * starts from this one's days and distance once recovery is over. Shows nothing without a finish time to go by.
 */
export function NextGoals({ units, today, onStart }: { units: Units; today: string; onStart: (preset: PlanPreset) => void }) {
  const auth = useAuth()
  const id = useId()
  const [data, setData] = useState<Goals | null>(null)
  const [picked, setPicked] = useState<string | null>(null)
  useEffect(() => {
    let live = true
    auth.getToken().then((token) => token ? api.me.journey.nextGoals(token) : null)
      .then((found) => { if (live) setData(found) })
      // Only advice: the choices below it work without it.
      .catch(() => undefined)
    return () => { live = false }
  }, [auth])

  const goals = data?.goals
  const finish = data?.finishTime ? parseTimeSpan(data.finishTime) : null
  if (!data || !goals || finish === null) return null
  const all = [...goals.sameDistance, ...goals.otherDistances]
  const chosen = all.find((goal) => keyOf(goal) === picked) ?? all.find((goal) => keyOf(goal) === keyOf(goals.recommended)) ?? goals.recommended
  const preset = presetFor(chosen, data, today)
  const row = (goal: NextGoal, withDistance: boolean) => {
    const seconds = parseTimeSpan(goal.goal)
    return seconds === null ? null : (
      <label key={keyOf(goal)} className="next-goal">
        <input type="radio" name={`${id}-goal`} checked={keyOf(goal) === keyOf(chosen)} onChange={() => setPicked(keyOf(goal))} />
        <span><strong>{withDistance ? `${distanceName(goal.distanceKm, units)} · ` : ''}<span className="mono">{formatDuration(seconds)}</span></strong>{' '}
          {keyOf(goal) === keyOf(goals.recommended) && <span className="field-help">Recommended</span>}</span>{' '}
        <span>{FEASIBILITY[goal.feasibility]}</span>
      </label>
    )
  }
  return (
    <section className="panel next-goals" aria-labelledby={`${id}-title`}>
      <p className="plan-kicker">What’s next?</p>
      <h2 id={`${id}-title`} className="next-chapter-title">You finished in {formatDuration(finish)}.</h2>
      <p>Here’s what you could work towards next{data.raceName ? ` after ${data.raceName}` : ''}, and how big an ask each one is.</p>
      <fieldset className="next-goal-list">
        <legend className="field-label">{distanceName(data.distanceKm!, units)}</legend>
        {goals.sameDistance.map((goal) => row(goal, false))}
      </fieldset>
      {goals.otherDistances.length > 0 && (
        <details className="disclosure">
          <summary>Explore other distances</summary>
          <fieldset className="next-goal-list">
            <legend className="visually-hidden">Other distances</legend>
            {goals.otherDistances.map((goal) => row(goal, true))}
          </fieldset>
        </details>
      )}
      <p className="field-help">{preset.weeks} weeks, {preset.runDays.length} runs a week, from {formatDate(preset.startOn, 'long')}, once you’ve recovered. You choose the race and can change anything.</p>
      <button type="button" className="button button-primary" onClick={() => onStart(preset)}>Build my next plan</button>
    </section>
  )
}
