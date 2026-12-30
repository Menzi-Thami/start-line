import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError } from '../../lib/api-client'
import { formatDate, inUnits, type Units } from '../../lib/format'
import type { LevelPreview, LevelRequest, PlanLevel, TrainingLevel, TrainingPlan } from '../../lib/types'
import { ChangedWeek } from '../coaching/ChangedWeek'
import { CLEARS_CHANGES } from '../plan/break-math'
import { problemMessage } from '../plan/problem'
import { EffortTable } from './EffortTable'
import { LevelChoice } from './LevelChoice'
import { planWords, workoutsFor } from './level-words'
import { WorkoutsChoice } from './WorkoutsChoice'
import './levels.css'

export interface LevelActions {
  /** How hard the plan is now, and whether it can still be changed. */
  get: () => Promise<PlanLevel>
  preview: (change: LevelRequest) => Promise<LevelPreview>
  apply: (change: LevelRequest, token: string) => Promise<void>
  /** Reads the saved plan again and shows it, and says how hard it is. For when a change may have been saved, or the plan moved on. */
  reload: () => Promise<{ level: TrainingLevel | null; workouts: TrainingLevel | null }>
}

/** The plan moved on, or nothing says whether the change was saved: no answer, or one from a server that fell over. */
const mayHaveMoved = (e: unknown) => e instanceof ApiError && (e.status === 409 || e.status === 0 || e.status >= 500)

const HOW_HARD: Record<TrainingLevel, number> = { Easy: 0, Medium: 1, Hard: 2 }

const AHEAD = 'How far each kind of run gets in the weeks ahead of you, if you changed now. With a different workout difficulty, you see its runs in the preview.'

interface Props {
  plan: TrainingPlan
  units: Units
  actions: LevelActions
  /** The runner is finished here: their plan changed, or they kept it. Says so in words. */
  onDone: (message: string) => void
}

/** Makes a saved plan easier or harder from next week on. The runner sees the new weeks before anything is saved. */
export function LevelSwitch({ plan, units, actions, onDone }: Props) {
  const [now, setNow] = useState<PlanLevel | null>(null)
  const [level, setLevel] = useState<TrainingLevel | null>(null)
  const [workouts, setWorkouts] = useState<TrainingLevel | null>(null)
  // Workouts the runner picked here stay when they try another level; ones that came with the plan don't.
  const [pickedWorkouts, setPickedWorkouts] = useState(false)
  const [workoutsOpen, setWorkoutsOpen] = useState(false)
  const [preview, setPreview] = useState<{ change: LevelRequest; result: LevelPreview } | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [attempt, setAttempt] = useState(0)
  const working = useRef(false)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const choiceRef = useRef<HTMLDivElement>(null)
  const noticeRef = useRef<HTMLParagraphElement>(null)
  const retryRef = useRef<HTMLButtonElement>(null)
  // Set when what had the focus goes away: the next thing to act on or read takes it.
  const returning = useRef(false)
  // The page hands over fresh actions each time it draws; asking how hard the plan is belongs to opening this, not to that.
  const get = useRef(actions.get)
  useEffect(() => { get.current = actions.get }, [actions.get])

  useEffect(() => {
    let active = true
    get.current().then((found) => {
      if (!active) return
      setNow(found)
      setLevel(found.level)
      setWorkouts(found.workouts)
      setWorkoutsOpen(found.workouts !== null)
    }).catch((e: unknown) => { if (active) setError(problemMessage(e)) })
    return () => { active = false }
  }, [attempt])

  const token = preview?.result.token
  useEffect(() => {
    if (token) headingRef.current?.focus()
  }, [token])
  useEffect(() => {
    if (!returning.current || preview) return
    const next = noticeRef.current ?? retryRef.current ?? choiceRef.current?.querySelector<HTMLInputElement>('.level-card input:checked')
    if (!next) return
    next.focus()
    returning.current = false
  }, [preview, now, error])
  const backToChoice = () => { returning.current = true; setPreview(null) }

  const run = useCallback(async (work: () => Promise<void>) => {
    if (working.current) return
    working.current = true
    setBusy(true)
    setError(null)
    try {
      await work()
    } catch (e) {
      setError(problemMessage(e))
    } finally {
      working.current = false
      setBusy(false)
    }
  }, [])

  const look = (change: LevelRequest) => run(async () => setPreview({ change, result: await actions.preview(change) }))
  // Each card's figures are for that level with workouts to match, and the plan's own card for the plan as it is.
  const workoutsOnCard = (of: TrainingLevel) => of === now?.level ? now.workouts : null
  const pickLevel = (picked: TrainingLevel) => {
    setLevel(picked)
    if (!pickedWorkouts) setWorkouts(workoutsOnCard(picked))
    if (now?.workouts) setWorkoutsOpen(true)
  }
  const use = ({ change, result }: { change: LevelRequest; result: LevelPreview }) => run(async () => {
    try {
      await actions.apply(change, result.token)
    } catch (e) {
      if (!mayHaveMoved(e)) throw e
      const held = await actions.reload().catch(() => null)
      if (!held) throw e
      if (held.level !== change.level || workoutsFor(change.level, held.workouts) !== change.workouts) {
        // Without a fresh reading of the level the cards would be for the old plan, so the runner is asked to try again.
        const found = await actions.get().catch((failure: unknown) => { backToChoice(); setNow(null); throw failure })
        setNow(found)
        if (!found.canChange) { backToChoice(); throw e }
        if (found.workouts) setWorkoutsOpen(true)
        // The plan moved on since they looked: say so, and show what the change gives now. If it can't, back to the choice.
        if ((e as ApiError).status === 409) {
          const fresh = await actions.preview(change).catch((failure: unknown) => { backToChoice(); throw failure })
          setPreview({ change, result: fresh })
        }
        throw e
      }
    }
    onDone(`Your plan has changed: ${planWords(change.level, change.workouts).toLowerCase()} from ${formatDate(result.from)}.`)
  })

  const problem = error && <p className="field-error" role="alert">{error}</p>
  if (!now) {
    return (
      <div className="level-switch">
        {problem || <p className="field-help" role="status">Checking your plan…</p>}
        {error && <div className="submit-row"><button ref={retryRef} type="button" className="button button-quiet" onClick={() => { returning.current = true; setError(null); setAttempt((n) => n + 1) }}>Try again</button></div>}
      </div>
    )
  }
  if (!now.canChange) {
    return (
      <div className="level-switch">
        {error && <p ref={noticeRef} tabIndex={-1} className="field-error" role="alert">{error} Your change wasn’t saved.</p>}
        <p role="status">{now.whyNot ?? 'This plan can’t be made easier or harder now.'}</p>
      </div>
    )
  }

  if (preview) {
    const { change, result } = preview
    const started = result.from > plan.startDate
    const clearsChanges = plan.adjustments?.some((a) => a.date >= result.from || (a.movedFrom ?? '') >= result.from)
    return (
      <div className="level-switch">
        <h3 ref={headingRef} tabIndex={-1}>{planWords(result.level, result.workouts)}</h3>
        <p>{started ? `Starts ${formatDate(result.from, 'long')}. Weeks you’ve already done stay as they are.` : `Your plan hasn’t started yet, so all of it changes, from ${formatDate(result.from, 'long')}.`}</p>
        {clearsChanges && <p>{CLEARS_CHANGES}</p>}
        <EffortTable units={units} columns={[{ title: 'Now', effort: result.before }, { title: 'New', effort: result.after, chosen: true }]} />
        {result.warnings.length > 0 && (
          <div className="callout" role="note"><ul>{result.warnings.map((w) => <li key={w.code}>{inUnits(w.message, units)}</li>)}</ul></div>
        )}
        <h4>Your new weeks</h4>
        <ul className="level-weeks">
          {result.weeks.map((week) => <li key={week.startDate}><ChangedWeek week={week} before={plan.weeks.find((w) => w.startDate === week.startDate)} units={units} /></li>)}
        </ul>
        <p className="field-help">This is a preview. Your plan hasn’t changed.</p>
        {problem}
        <div className="submit-row">
          <button type="button" className="button button-primary" disabled={busy} aria-busy={busy} onClick={() => void use({ change, result })}>{busy ? 'One moment…' : 'Use this plan'}</button>
          <button type="button" className="button button-quiet" disabled={busy} onClick={() => { setError(null); backToChoice() }}>Try another level</button>
          <button type="button" className="button button-quiet" disabled={busy} onClick={() => onDone('Your plan stays as it is.')}>Keep my plan</button>
        </div>
      </div>
    )
  }

  const change = level && { level, workouts: workoutsFor(level, workouts) }
  const same = !!change && change.level === now.level && change.workouts === workoutsFor(change.level, now.workouts)
  return (
    <div className="level-switch" ref={choiceRef}>
      {!now.level && <p>Your plan was made before you could choose. Pick a level to see what would change. Nothing changes unless you say so.</p>}
      <LevelChoice value={level} onChange={pickLevel} units={units} current={now.level} levels={now.levels} about={AHEAD}
        suggestion={now.suggested ? { level: now.suggested, reason: now.reason } : null} />
      <details className="disclosure" open={workoutsOpen} onToggle={(event) => setWorkoutsOpen(event.currentTarget.open)}>
        <summary>Workout difficulty</summary>
        {now.level && now.workouts && (
          <p className="field-help">
            Your {now.level.toLowerCase()} plan has {now.workouts.toLowerCase()} workouts. Pick another level and its workouts match it, unless you choose others here.
            {HOW_HARD[now.workouts] > HOW_HARD[now.level] && ` To make only the workouts easier, keep ${now.level} and choose ${now.level} here.`}
          </p>
        )}
        <WorkoutsChoice value={workouts} onChange={(picked) => { setPickedWorkouts(true); setWorkouts(picked) }} />
        {change && change.workouts !== workoutsOnCard(change.level) && <p className="field-help" role="status">The figures above don’t include this choice. ‘Show what changes’ gives you the ones that do.</p>}
      </details>
      {problem}
      <div className="submit-row">
        <button type="button" className="button" disabled={busy || !change || same} aria-busy={busy} onClick={() => change && void look(change)}>{busy ? 'Working it out…' : 'Show what changes'}</button>
      </div>
    </div>
  )
}
