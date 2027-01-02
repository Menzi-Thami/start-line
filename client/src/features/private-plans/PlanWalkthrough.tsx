import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { useAuth } from '../../app/auth-context'
import { api, type PrivatePreview } from '../../lib/api-client'
import { formatDate, formatDistance } from '../../lib/format'
import { prefersMotion } from '../../lib/motion'
import type { DayOfWeek, PreparedPlan } from '../../lib/types'
import { JOURNEY_CHANGED } from '../journey/useJourney'
import { EverySession, PlanDayPicker } from './plan-review'
import { WalkthroughClip } from './WalkthroughClip'
import './walkthrough.css'

const words = (error: unknown, otherwise: string) => error instanceof Error ? error.message : otherwise
const sameDays = (a: readonly DayOfWeek[], b: readonly DayOfWeek[]) => [...a].sort().join() === [...b].sort().join()

/**
 * A plan made for this runner, explained one clip at a time: what it is, why, and how to run each run. Then they choose
 * their days and accept it. Nothing changes before they do, and they can close it at any point. A plan already accepted
 * shows the clips alone.
 */
export function PlanWalkthrough({ prepared, onClose, onAccepted }: { prepared: PreparedPlan; onClose: () => void; onAccepted: () => void }) {
  const auth = useAuth()
  const titleId = useId()
  // Whether it was already accepted when it was opened: accepting it here must not take the last page away.
  const [watching] = useState(prepared.accepted)
  const [step, setStep] = useState(0)
  // The step where motion was paused: that clip freezes, and the ones after it open as still pictures.
  const [paused, setPaused] = useState<number | null>(null)
  const [preview, setPreview] = useState<PrivatePreview | null>(null)
  const [runDays, setRunDays] = useState<DayOfWeek[]>([])
  const [longRunDay, setLongRunDay] = useState<DayOfWeek | null>(null)
  const [consent, setConsent] = useState(false)
  const [busy, setBusy] = useState(false)
  const [failed, setFailed] = useState<string | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const dialog = useRef<HTMLDivElement>(null)
  const heading = useRef<HTMLHeadingElement>(null)
  const close = useRef(onClose)
  const mounted = useRef(true)
  useLayoutEffect(() => { close.current = onClose })

  const token = async () => { const value = await auth.getToken(); if (!value) throw new Error('Sign in again to open your plan.'); return value }
  const show = (found: PrivatePreview) => { setPreview(found); setRunDays(found.days?.runDays ?? []); setLongRunDay(found.days?.longRunDay ?? null) }
  const load = async () => {
    setFailed(null)
    try { const found = await api.me.previewPreparedPlan(await token(), prepared.id); if (mounted.current) show(found) }
    catch (error) { if (mounted.current) setFailed(words(error, 'Your plan couldn’t load. Your current plan is unchanged.')) }
  }
  const first = useRef(load)
  useEffect(() => {
    mounted.current = true
    if (!watching) void first.current()
    return () => { mounted.current = false }
  }, [watching])

  // A real dialog: focus moves in and stays in, Escape leaves, the page behind doesn't scroll, and focus goes back.
  useEffect(() => {
    const previous = document.activeElement instanceof HTMLElement ? document.activeElement : null
    const overflow = document.body.style.overflow
    document.body.style.overflow = 'hidden'
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') { event.preventDefault(); close.current(); return }
      if (event.key !== 'Tab') return
      const controls = [...dialog.current?.querySelectorAll<HTMLElement>('button:not(:disabled), input:not(:disabled), summary') ?? []]
      const [start, end] = [controls[0], controls.at(-1)]
      if (!start || !end) return
      const at = document.activeElement
      if (!dialog.current?.contains(at)) { event.preventDefault(); start.focus() }
      else if (event.shiftKey && (at === start || at === heading.current)) { event.preventDefault(); end.focus() }
      else if (!event.shiftKey && at === end) { event.preventDefault(); start.focus() }
    }
    document.addEventListener('keydown', onKey)
    return () => {
      document.removeEventListener('keydown', onKey)
      document.body.style.overflow = overflow
      // The card that opened it is gone once the plan is accepted.
      const back = previous?.isConnected && previous !== document.body ? previous : document.getElementById('main-content')
      back?.focus({ preventScroll: true })
    }
  }, [])

  const { pages } = prepared
  const choosing = !watching && preview?.days ? 1 : 0
  const days = choosing ? pages.length : -1
  const review = watching ? -1 : pages.length + choosing
  const last = watching ? pages.length - 1 : review + 1
  const steps = last + 1
  const page = pages[step]

  const go = (to: number) => { setMessage(null); setStep(Math.max(0, Math.min(to, last))) }
  const applyDays = async () => {
    const shown = preview?.days
    if (!shown || !longRunDay || busy) return
    if (longRunDay === shown.longRunDay && sameDays(runDays, shown.runDays)) {
      // The second tap of a double tap on Next lands here, before they could have seen the days.
      if (performance.now() - opened.current > 350) go(review)
      return
    }
    setBusy(true); setConsent(false); setMessage(null)
    try {
      const found = await api.me.previewPreparedPlan(await token(), prepared.id, { runDays, longRunDay })
      if (!mounted.current) return
      show(found); setStep(review)
    } catch (error) { if (mounted.current) setMessage(words(error, 'Couldn’t use those days. Your current plan is unchanged.')) }
    finally { if (mounted.current) setBusy(false) }
  }
  const accept = async () => {
    if (!preview || !consent || busy) return
    setBusy(true); setMessage(null)
    try {
      await api.me.activatePrivateImport(await token(), preview.importId, preview.token)
      window.dispatchEvent(new Event(JOURNEY_CHANGED))
      onAccepted()
      if (mounted.current) setStep(last)
    } catch (error) {
      // Kept open too long, or the current plan changed meanwhile: a fresh look with the same days, for them to agree to again.
      if (!mounted.current) return
      setConsent(false)
      try {
        const again = await api.me.previewPreparedPlan(await token(), prepared.id, longRunDay ? { runDays, longRunDay } : undefined)
        if (mounted.current) { show(again); setMessage(`${words(error, 'That didn’t save.')} Nothing has changed yet: check your plan and try once more.`) }
      } catch { if (mounted.current) setMessage(words(error, 'That didn’t save. Your current plan is unchanged.')) }
    } finally { if (mounted.current) setBusy(false) }
  }

  const finished = !watching && step === last
  // Each page starts at its own top, and is read out from its title: also when the plan arrives and the page under them changes.
  const place = page ? `page-${step}` : step === days ? 'days' : finished ? 'done' : preview ? 'review' : 'waiting'
  const opened = useRef(0)
  useEffect(() => { opened.current = performance.now(); dialog.current?.scrollTo?.({ top: 0 }); heading.current?.focus({ preventScroll: true }) }, [place])
  const firstWeek = preview?.plan.weeks[0]
  const title = page?.title ?? (step === days ? 'Now pick your days' : step === review ? 'Your first week' : 'You’re all set!')
  return createPortal(
    <div className="walkthrough" role="dialog" aria-modal="true" aria-labelledby={titleId} ref={dialog}>
      <div className="walkthrough-stage">
        <div className="walkthrough-top">
          <p className="walkthrough-count">{step + 1} of {steps}</p>
          <button type="button" className="button button-quiet" onClick={onClose}>Close</button>
        </div>
        <div className="walkthrough-progress" aria-hidden="true">{Array.from({ length: steps }, (_, i) => <i key={i} className={i <= step ? 'is-seen' : undefined} />)}</div>
        {(page || finished) && <div className="walkthrough-clip" key={step}>
          <WalkthroughClip scene={page?.scene ?? 'Hello'} weeks={prepared.weeks} paused={paused !== null} still={paused !== null && paused !== step} />
          {prefersMotion() && <button type="button" className="walkthrough-pause" aria-label={paused === null ? 'Pause animation' : 'Play animation'} onClick={() => setPaused(paused === null ? step : null)}>{paused === null ? 'Pause' : 'Play'}</button>}
        </div>}
        <div className="walkthrough-words" key={`words-${step}`}>
          <h2 id={titleId} ref={heading} tabIndex={-1}>{title}</h2>
          {page && <>
            {page.lines.map(line => <p key={line}>{line}</p>)}
            {page.facts && page.facts.length > 0 && <dl>{page.facts.map(fact => <div key={fact.label}><dt>{fact.label}</dt><dd>{fact.value}</dd></div>)}</dl>}
          </>}
          {step === days && <>
            <p>You know your week best. Your runs move to the days you choose.</p>
            <PlanDayPicker runDays={runDays} longRunDay={longRunDay} onChange={(run, long) => { setRunDays(run); setLongRunDay(long); setMessage(null) }} />
          </>}
          {step === review && (preview && firstWeek ? <>
            <p>This is how it starts. Have a look, then make it yours.</p>
            <ul className="walkthrough-week">{firstWeek.sessions.map(session => <li key={session.prescriptionId ?? `${session.date}|${session.type}`}><span>{formatDate(session.date)}</span><strong>{session.title}</strong>{session.distanceKm > 0 && <span className="mono">{formatDistance(session.distanceKm, 'km')}</span>}</li>)}</ul>
            {(preview.warnings?.length ?? 0) > 0 && <div className="callout" role="note" aria-label="Paces to check">{preview.warnings!.map(warning => <p key={warning}>{warning}</p>)}</div>}
            <EverySession plan={preview.plan} />
            <label className="check-field"><input type="checkbox" checked={consent} onChange={event => setConsent(event.target.checked)} />I’ve looked at this plan and want to use it{preview.replacesCurrent ? '. My current plan is archived, with its history kept' : ''}.</label>
          </> : <p role={failed ? 'alert' : 'status'}>{failed ?? 'Getting your plan ready…'}</p>)}
          {finished && <p>Your new plan is in. Take the first run easy, and enjoy it.</p>}
          {message && <p className="walkthrough-message" role="alert">{message}</p>}
        </div>
        <div className="walkthrough-actions">
          {step > 0 && !finished && <button type="button" className="button button-quiet" disabled={busy} onClick={() => go(step - 1)}>Back</button>}
          {step === days ? <button type="button" className="button button-primary" disabled={!longRunDay || busy} aria-busy={busy} onClick={() => void applyDays()}>{busy ? 'Moving your runs…' : 'Use these days'}</button>
            : step === review ? (preview ? <button type="button" className="button button-primary" disabled={!consent || busy} aria-busy={busy} onClick={() => void accept()}>{busy ? 'Saving…' : 'Start my plan'}</button>
              : failed && <button type="button" className="button button-primary" onClick={() => void load()}>Try again</button>)
              : step === last ? <button type="button" className="button button-primary" onClick={onClose}>{watching ? 'Done' : 'Let’s go'}</button>
                : <button type="button" className="button button-primary" onClick={() => go(step + 1)}>Next</button>}
        </div>
      </div>
    </div>,
    document.body,
  )
}
