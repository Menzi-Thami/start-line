import { useEffect, useRef, useState } from 'react'
import { formatDate, formatDistance, formatDuration, type Units } from '../../lib/format'
import { ApiError } from '../../lib/api-client'
import type { ActivitySummary, BreakRequest, LifeChange, Session, TrainingPlan } from '../../lib/types'
import { PostRunRating } from '../coaching/PostRunRating'
import { dismissPrompt, dismissRating } from '../coaching/rating-dismissal'
import { CHANGED_SINCE, type SessionCoach } from '../coaching/useCheckIns'
import { PlanBreakForm } from '../plan/PlanBreak'
import { sessionKey } from '../plan/plan-math'
import { catchUp, promptKey, type CatchUp } from './catch-up'

const weekday = (date: string) => formatDate(date, 'dayName')
const planned = (session: Session, units: Units) => `${session.title}${session.distanceKm > 0 ? `, ${formatDistance(session.distanceKm, units)}` : ''}`

/** How much was run: the time for a treadmill run without a distance. */
const amount = (run: ActivitySummary, units: Units) => run.distanceKm > 0 ? formatDistance(run.distanceKm, units) : `for ${formatDuration(run.movingSeconds)}`

const AWAY: readonly { label: string; reason: BreakRequest['reason'] }[] = [
  { label: 'Ill', reason: 'Illness' },
  { label: 'Injured', reason: 'Injury' },
  { label: 'Away', reason: 'Travel' },
  { label: 'Busy', reason: 'Work' },
]

type Outcome = { text: string; undo?: () => Promise<void>; openDay?: string }

/** One question about the days gone by, so runs and missed runs sort themselves with a tap. The runner always decides. */
export function CatchUpCard({ plan, runs, coach, units, connected, onOpenDay, onOpenRuns, onGone }: {
  plan: TrainingPlan; runs: readonly ActivitySummary[] | undefined; coach: SessionCoach; units: Units; connected: boolean
  onOpenDay?: (date: string) => void; onOpenRuns: () => void
  /** The card left the screen with the keyboard on it. */
  onGone?: () => void
}) {
  // Once asked, the question stays put until it's answered: its answer would otherwise take it off the screen halfway.
  const [asked, setAsked] = useState<CatchUp | null>(null)
  const [outcome, setOutcome] = useState<Outcome | null>(null)
  const [closed, setClosed] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const working = useRef(false)
  /** The answer this card saved, which it may change again while it's still the latest. */
  const savedHere = useRef<{ key: string; version?: string | null }>({ key: '' })
  const message = useRef<HTMLParagraphElement>(null)
  useEffect(() => { if (outcome) message.current?.focus({ preventScroll: true }) }, [outcome])

  const value = asked ?? catchUp(plan, runs, coach, connected)
  if (closed) return null

  /** Answered or changed on another device meanwhile: say so and stop asking, so nothing said there is saved over. */
  const settled = (reason: unknown) => {
    if (!(reason instanceof ApiError) || reason.status !== 409) return false
    setAsked(null)
    // Once answered here, the later change may have been made on this device too.
    setOutcome({ text: reason.code !== 'check_in_changed' ? reason.message
      : outcome?.undo || savedHere.current.key ? CHANGED_SINCE : 'You’ve already answered this on another device.' })
    return true
  }
  const answering: SessionCoach = { ...coach, save: async (session, answers) => {
    setAsked(value)
    try {
      // Read since the question was asked, or still unread: either way it was answered elsewhere.
      const [existing, mine] = [coach.get(session), savedHere.current]
      if (existing && (mine.key !== sessionKey(session) || (mine.version && existing.version && mine.version !== existing.version)))
        throw new ApiError(CHANGED_SINCE, 409, {}, 'check_in_changed')
      const saved = await (coach.answer ?? coach.save)(session, answers)
      savedHere.current = { key: sessionKey(session), version: saved?.version }
      return saved
    } catch (reason) { settled(reason); throw reason }
  } }
  const run = async (work: () => Promise<Outcome | null>) => {
    if (working.current) return
    working.current = true
    setBusy(true)
    setError(null)
    setAsked(value)
    try {
      setOutcome(await work())
    } catch (e) {
      if (!settled(e)) setError(e instanceof Error ? e.message : 'That didn’t work. Try again.')
    } finally {
      working.current = false
      setBusy(false)
    }
  }
  const dismiss = () => {
    if (value) dismissPrompt(promptKey(value))
    setClosed(true)
    onGone?.()
  }
  // The question comes back once the plan has been read again, so the keyboard waits at the top of the page.
  const undo = (work: () => Promise<void>) => void run(async () => { await work(); savedHere.current = { key: '' }; setAsked(null); onGone?.(); return null })

  if (outcome) {
    return (
      <section className="panel home-card home-catch-up" aria-label="Your last few days">
        <p ref={message} tabIndex={-1} role="status">{outcome.text}</p>
        <div className="submit-row">
          {outcome.openDay && onOpenDay && <button type="button" className="button button-quiet" onClick={() => onOpenDay(outcome.openDay!)}>Say how it felt</button>}
          {outcome.undo && <button type="button" className="link-button" disabled={busy} onClick={() => undo(outcome.undo!)}>Undo</button>}
        </div>
        {error && <p className="field-error" role="alert">{error}</p>}
      </section>
    )
  }

  if (!value) return null
  return (
    <section className="panel home-card home-catch-up" aria-label="Your last few days">
      {value.kind === 'ran' && <Ran key={promptKey(value)} value={value} units={units} coach={answering} onAsk={() => setAsked(value)}
        onDismiss={() => { dismissRating(plan, value.session); dismiss() }} />}
      {value.kind === 'match' && <>
        <h2 className="home-card-heading">Was this {weekday(value.session.date)}’s run?</h2>
        <p>You ran {amount(value.run, units)} on {weekday(value.run.localDate)}. {weekday(value.session.date)} had {planned(value.session, units)}, with no run logged.</p>
        <div className="submit-row">
          <button type="button" className="button button-primary" disabled={busy || !coach.match} onClick={() => void run(async () => {
            const { session, run: recorded } = value
            const saved = await coach.match!(session, recorded)
            const ran = saved.date
            return {
              text: `Done. ${session.title} is ticked on ${weekday(ran)}.`, openDay: ran,
              undo: () => coach.undoMatch!(ran, session.type, saved.version),
            }
          })}>Yes, that was it</button>
          <button type="button" className="button button-quiet" disabled={busy} onClick={dismiss}>No, another run</button>
        </div>
      </>}
      {value.kind === 'missed' && <Missed key={promptKey(value)} plan={plan} session={value.session} coach={answering} busy={busy} onAsk={() => setAsked(value)} onDismiss={dismiss} run={run} />}
      {value.kind === 'quiet' && <Quiet plan={plan} value={value} coach={coach} units={units} onAsk={() => setAsked(value)}
        onSaved={() => setOutcome({ text: 'Your plan now knows about your time off. You’ll find the way back in your week.' })}
        onRunning={() => { dismiss(); onOpenRuns() }} />}
      {error && <p className="field-error" role="alert">{error}</p>}
    </section>
  )
}

function Ran({ value, units, coach, onAsk, onDismiss }: { value: CatchUp & { kind: 'ran' }; units: Units; coach: SessionCoach; onAsk: () => void; onDismiss: () => void }) {
  return <>
    <h2 className="home-card-heading">How was {weekday(value.session.date)}’s run?</h2>
    <p>{value.session.title}: you ran {amount(value.run, units)}.</p>
    {/* Half filled in, it stays: a run arriving meanwhile would otherwise swap the question. */}
    <div onChange={onAsk} onClick={onAsk}><PostRunRating session={value.session} coach={coach} quickTick onDismiss={onDismiss} /></div>
  </>
}

function Missed({ plan, session, coach, busy, onAsk, onDismiss, run }: {
  plan: TrainingPlan; session: Session; coach: SessionCoach; busy: boolean; onAsk: () => void; onDismiss: () => void
  run: (work: () => Promise<Outcome | null>) => Promise<void>
}) {
  const [logging, setLogging] = useState(false)
  const question = useRef<HTMLHeadingElement>(null)
  useEffect(() => { if (logging) question.current?.focus({ preventScroll: true }) }, [logging])
  const [moveTo, setMoveTo] = useState<string | null>(null)
  // A private plan never makes up a missed run.
  const life = plan.isPrivate ? undefined : coach.adjustments?.life
  const preview = useRef(life?.preview)
  // Undo puts the day it moved to back as the plan wrote it, so a day the runner has already changed isn't offered here.
  const untouched = useRef((_date: string): boolean => true)
  useEffect(() => {
    preview.current = life?.preview
    untouched.current = date => !plan.adjustments?.some(change => change.date === date || change.movedFrom === date)
  })
  useEffect(() => {
    let cancelled = false
    preview.current?.({ situation: 'MissedRun', date: session.date, canRun: true })
      .then(result => { if (!cancelled) setMoveTo(untouched.current(session.date) ? result.moveTargets.find(untouched.current) ?? null : null) })
      // Without a day to offer, the other answers still work.
      .catch(() => undefined)
    return () => { cancelled = true }
  }, [session.date])
  const day = weekday(session.date)

  if (logging) return <>
    <h2 ref={question} tabIndex={-1} className="home-card-heading">How was {day}’s run?</h2>
    <PostRunRating session={session} coach={coach} quickTick onDismiss={() => setLogging(false)} />
  </>
  return <>
    <h2 className="home-card-heading">Did you run on {day}?</h2>
    <p>{session.title} is still open. {moveTo ? 'There’s room for it later this week, or let it go: one missed run won’t change your race.' : 'If you missed it, let it go: one missed run won’t change your race.'}</p>
    <div className="submit-row">
      {moveTo && <button type="button" className="button button-primary" disabled={busy} onClick={() => void run(async () => {
        const change: LifeChange = { situation: 'MissedRun', date: session.date, canRun: true, moveTo }
        const proposal = await life!.preview(change)
        await life!.apply(change, proposal.token)
        return { text: `${session.title} is now on ${weekday(moveTo)}.`, undo: () => life!.restore(proposal.changes.map(item => item.date)) }
      })}>Move it to {weekday(moveTo)}</button>}
      <button type="button" className="button button-quiet" disabled={busy} onClick={() => { onAsk(); setLogging(true) }}>Yes, I ran it</button>
      <button type="button" className="button button-quiet" disabled={busy} onClick={() => void run(async () => {
        const saved = await coach.save(session, { status: 'Skipped', effort: null, distanceUnreported: false })
        return { text: `${day}’s run is off your list. On to the next one.`, undo: () => coach.remove(session, saved?.version) }
      })}>Let it go</button>
    </div>
    <button type="button" className="link-button" onClick={onDismiss}>Not now</button>
  </>
}

function Quiet({ plan, value, coach, units, onAsk, onSaved, onRunning }: {
  plan: TrainingPlan; value: CatchUp & { kind: 'quiet' }; coach: SessionCoach; units: Units; onAsk: () => void; onSaved: () => void; onRunning: () => void
}) {
  const [reason, setReason] = useState<BreakRequest['reason'] | null>(null)
  const actions = coach.adjustments?.breaks
  if (reason && actions) return <>
    <h2 className="home-card-heading">When were you off?</h2>
    <PlanBreakForm plan={plan} today={coach.today} units={units} actions={actions} from={value.from} back={coach.today} reason={reason}
      onDone={saved => { if (saved) onSaved() }} />
    <button type="button" className="link-button" onClick={() => setReason(null)}>Back</button>
  </>
  return <>
    <h2 className="home-card-heading">Is everything all right?</h2>
    <p>There’s been no run for {value.days} days. Tell us why, and your plan will ease you back in.</p>
    <div className="submit-row">
      {actions && AWAY.map(item => <button key={item.reason} type="button" className="button button-quiet" onClick={() => { onAsk(); setReason(item.reason) }}>{item.label}</button>)}
    </div>
    <button type="button" className="link-button" onClick={onRunning}>I’ve been running</button>
  </>
}
