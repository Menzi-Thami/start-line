import { useEffect, useRef, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api, type PrivatePreview } from '../../lib/api-client'
import type { DayOfWeek } from '../../lib/types'
import { formatDate, formatDistance } from '../../lib/format'
import { JOURNEY_CHANGED } from '../journey/useJourney'
import { EverySession, PlanDayPicker } from './plan-review'
import { WaitingPlan } from './WaitingPlan'

/** No file contents, preview tokens or prescriptions enter browser storage or URLs. */
export function PrivateImport() {
  const auth = useAuth()
  const [enabled, setEnabled] = useState(false)
  const [preview, setPreview] = useState<PrivatePreview | null>(null)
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
    <WaitingPlan again />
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
        <PlanDayPicker runDays={runDays} longRunDay={longRunDay} onChange={(days, long) => { setRunDays(days); setLongRunDay(long); setConsent(false); setMessage(null) }} />
        {daysChanged && <button type="button" className="button" disabled={!longRunDay || busy !== null} aria-busy={busy === 'days'} onClick={() => void applyDays()}>{busy === 'days' ? 'Moving your runs…' : 'Use these days'}</button>}
      </div>}
      <EverySession plan={preview.plan} summaryRef={review} />
      <label className="check-field"><input type="checkbox" checked={consent} disabled={daysChanged} onChange={event => setConsent(event.target.checked)} />I reviewed this prescription and agree to make it current{preview.replacesCurrent ? ', archiving my current plan and keeping its history' : ''}.</label>
      <div className="submit-row"><button type="button" className="button button-primary" disabled={!consent || daysChanged || busy !== null} aria-busy={busy === 'saving'} onClick={() => void activate()}>{busy === 'saving' ? 'Saving…' : 'Make prescription current'}</button><button type="button" className="button button-quiet" disabled={busy !== null} onClick={() => { sequence.current++; setPreview(null); setSource(null); setConsent(false) }}>Cancel preview</button></div>
    </section>}
    {busy === 'reading' && <p role="status" className="field-help">Checking your private prescription…</p>}
    {message && <p role="status">{message}</p>}
  </details>
}
