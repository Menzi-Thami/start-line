import { useEffect, useRef, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { DayOfWeek, PrivateDays, TrainingPlan } from '../../lib/types'
import { DayChoice, DayPills } from '../builder/controls'
import { formatDate, formatDistance } from '../../lib/format'
import { WorkoutCard } from '../plan/WorkoutCard'
import { JOURNEY_CHANGED } from '../journey/useJourney'

/** No file contents, preview tokens or prescriptions enter browser storage or URLs. */
export function PrivateImport() {
  const auth = useAuth()
  const [enabled, setEnabled] = useState(false)
  const [preview, setPreview] = useState<{ importId: string; token: string; expiresAt: string; replacesCurrent: boolean; plan: TrainingPlan; warnings?: string[]; days?: PrivateDays | null } | null>(null)
  // Kept in memory only, to preview the same file again on other days.
  const [source, setSource] = useState<object | null>(null)
  const [runDays, setRunDays] = useState<DayOfWeek[]>([])
  const [longRunDay, setLongRunDay] = useState<DayOfWeek | null>(null)
  const [consent, setConsent] = useState(false)
  const [busy, setBusy] = useState<'reading' | 'days' | 'saving' | null>(null)
  const [message, setMessage] = useState<string | null>(null)
  const sequence = useRef(0)
  const review = useRef<HTMLElement>(null)
  useEffect(() => {
    let cancelled = false
    const requests = sequence
    auth.getToken().then(token => token ? api.me.privateAccess(token) : null).then(access => {
      if (!cancelled) setEnabled(access?.enabled === true)
    }).catch(() => undefined)
    return () => { cancelled = true; requests.current++ }
  }, [auth])
  if (!enabled) return null
  const token = async () => { const value = await auth.getToken(); if (!value) throw new Error('Sign in again to import your prescription.'); return value }
  const read = async (file: File | undefined) => {
    const mine = ++sequence.current
    setPreview(null); setSource(null); setConsent(false); setMessage(null)
    if (!file) return
    setBusy('reading')
    try {
      if (file.size > 512 * 1024) throw new Error('Choose a JSON file smaller than 512 KB.')
      const payload: unknown = JSON.parse(await file.text())
      const found = await api.me.previewPrivateImport(await token(), payload)
      if (mine !== sequence.current) return
      setPreview(found); setSource(payload as object)
      setRunDays(found.days?.runDays ?? []); setLongRunDay(found.days?.longRunDay ?? null)
    } catch (error) { if (mine === sequence.current) setMessage(error instanceof Error ? error.message : 'Couldn’t preview this file. Your current plan is unchanged.') }
    finally { if (mine === sequence.current) setBusy(null) }
  }
  const shown = preview?.days
  const daysChanged = !!shown && (longRunDay !== shown.longRunDay || [...runDays].sort().join() !== [...shown.runDays].sort().join())
  const applyDays = async () => {
    if (!source || !longRunDay || busy) return
    const mine = ++sequence.current
    setBusy('days'); setConsent(false); setMessage(null)
    try {
      const found = await api.me.previewPrivateImport(await token(), { ...source, days: { runDays, longRunDay } })
      if (mine !== sequence.current) return
      setPreview(found); setMessage('Your plan now uses your days. Review it before you agree.')
      // The button that was pressed goes away, so the next thing to read takes the focus.
      review.current?.focus()
    } catch (error) { if (mine === sequence.current) setMessage(error instanceof Error ? error.message : 'Couldn’t use those days. Your current plan is unchanged.') }
    finally { if (mine === sequence.current) setBusy(null) }
  }
  const activate = async () => {
    if (!preview || !consent || daysChanged || busy) return
    const mine = ++sequence.current
    setBusy('saving'); setMessage(null)
    try {
      const saved = await api.me.activatePrivateImport(await token(), preview.importId, preview.token)
      if (mine !== sequence.current) return
      setPreview(null); setSource(null); setConsent(false)
      setMessage(saved.isCurrent ? 'Your private prescription is current. Open Plan to see your schedule.' : 'This import was already saved. Your current plan has since changed; open Home to review it.')
      window.dispatchEvent(new Event(JOURNEY_CHANGED))
    } catch (error) { if (mine === sequence.current) setMessage(error instanceof Error ? error.message : 'Couldn’t activate. Check your current plan before retrying.') }
    finally { if (mine === sequence.current) setBusy(null) }
  }
  return <details className="disclosure section">
    <summary>Private prescription</summary>
    <p>Choose your private JSON file to review it. Your current plan changes only after you approve.</p>
    <label className={`button${busy === 'reading' ? ' is-busy' : ''}`} aria-busy={busy === 'reading'}>
      {busy === 'reading' ? 'Checking your file…' : preview ? 'Choose a different file' : 'Choose prescription file'}
      <input className="visually-hidden" type="file" accept=".json,application/json" disabled={busy !== null}
        onChange={event => { const file = event.currentTarget.files?.[0]; event.currentTarget.value = ''; void read(file) }} />
    </label>
    {preview && <section aria-label="Private prescription preview">
      <h4>{preview.plan.race.name} · {formatDate(preview.plan.race.date)}</h4>
      <p>{formatDate(preview.plan.startDate)} to race day · {preview.plan.weeks.length} weeks · {formatDistance(preview.plan.weeks.reduce((km, week) => km + week.plannedKm, 0), 'km')}</p>
      {preview.warnings && preview.warnings.length > 0 && <div className="callout" role="note" aria-label="Paces to check">
        {preview.warnings.map(warning => <p key={warning}>{warning}</p>)}
        <p>You can still use this plan.</p>
      </div>}
      {shown && <div className="private-days">
        <DayPills legend="Which days can you run?" selected={runDays} onChange={days => { setRunDays(days); setConsent(false); setMessage(null); if (longRunDay && !days.includes(longRunDay)) setLongRunDay(null) }} />
        <DayChoice legend="Which one is your long run?" days={runDays} value={longRunDay} onChange={day => { setLongRunDay(day); setConsent(false); setMessage(null) }} />
        <p className="field-help">Some weeks keep their own days: race weeks, the week after a race, and a first week you start part-way through.</p>
        {daysChanged && <button type="button" className="button" disabled={!longRunDay || busy !== null} aria-busy={busy === 'days'} onClick={() => void applyDays()}>{busy === 'days' ? 'Moving your runs…' : 'Use these days'}</button>}
      </div>}
      <details className="disclosure"><summary ref={review}>Review every session</summary>
        {preview.plan.weeks.map(week => <div key={week.number}><h5>Week {week.number} · {formatDistance(week.plannedKm, 'km')}</h5><ul>{week.sessions.map(session => <li key={session.prescriptionId ?? `${session.date}|${session.type}`}><strong>{formatDate(session.date)} · {session.title}</strong>{session.distanceKm > 0 ? ` · ${formatDistance(session.distanceKm, 'km')}` : ''}{session.type === 'Strength' ? <p>{session.detail}</p> : <WorkoutCard session={session} units="km" showTitle={false} />}</li>)}</ul></div>)}
      </details>
      <label className="check-field"><input type="checkbox" checked={consent} disabled={daysChanged} onChange={event => setConsent(event.target.checked)} />I reviewed this prescription and agree to make it current{preview.replacesCurrent ? ', archiving my current plan and keeping its history' : ''}.</label>
      <div className="submit-row"><button type="button" className="button button-primary" disabled={!consent || daysChanged || busy !== null} aria-busy={busy === 'saving'} onClick={() => void activate()}>{busy === 'saving' ? 'Saving…' : 'Make prescription current'}</button><button type="button" className="button button-quiet" disabled={busy !== null} onClick={() => { sequence.current++; setPreview(null); setSource(null); setConsent(false) }}>Cancel preview</button></div>
    </section>}
    {busy === 'reading' && <p role="status" className="field-help">Checking your private prescription…</p>}
    {message && <p role="status">{message}</p>}
  </details>
}
