import { useEffect, useRef, useState } from 'react'
import { api, ApiError } from '../../lib/api-client'
import { formatDate, formatDistance, formatDuration, formatPaceRange, parseTimeSpan, type Units } from '../../lib/format'
import type { PrivateCoachPilot, PrivatePilotConsent, PrivatePilotChange, PrivatePilotPreview, TrainingPlan } from '../../lib/types'
import { clearPilotProposal, pendingPilotProposal } from './pilot-proposal'
import { ImportedTrainingEvidence } from './ImportedTrainingEvidence'
import { UpcomingPaces } from './TrainingChange'
import { TrainingOutlookBanner } from './TrainingOutlookBanner'
import { usePrivateCoachPilot } from './use-private-coach-pilot'
import './private-coach-pilot.css'

type Pilot = ReturnType<typeof usePrivateCoachPilot>

/** The banner is the only extra Home content. Owner controls live in Plan's disclosure. */
export function PrivateCoachPilotPanel({ planId, today, units, controls = false, evidenceKey = '', onPlanChanged, onManageEvidence }: {
  planId: string | null; today: string; units: Units; controls?: boolean; evidenceKey?: string; onManageEvidence?: () => void; onPlanChanged?: (plan: TrainingPlan) => void
}) {
  const pilot = usePrivateCoachPilot(planId, evidenceKey)
  const [paceNotice, setPaceNotice] = useState<{ planId: string; revision?: string } | null>(null)
  const [resultsRequest, setResultsRequest] = useState(0)
  const [proposal, setProposal] = useState(pendingPilotProposal)
  const [proposalNotice, setProposalNotice] = useState<string | null>(null)
  if (pilot.state.kind === 'hidden' || pilot.state.kind === 'loading') return null
  if (pilot.state.kind === 'error') return <div className="private-pilot-unavailable" role="status"><p>Your training outlook is unavailable.</p><button type="button" className="link-button" onClick={pilot.retry}>Retry training outlook</button></div>
  if (pilot.state.kind !== 'ready') return null
  const data = pilot.state.data
  const refreshTraining = async () => {
    const next = await pilot.run((token, signal) => api.me.privateCoachPilot.get(token, signal))
    if (!pilot.replace(next)) throw new Error('Plan changed.')
    onPlanChanged?.(next.plan)
    return next.plan
  }
  const raceDays = (Date.parse(data.plan.race.date) - Date.parse(today)) / 86400000
  return <>
    {Math.abs(data.plan.race.distanceKm - 42.195) <= 0.1 && raceDays > 0 && raceDays < 56 &&
      <p className="field-help">{raceDays < 28 ? 'Training targets are locked in the last four weeks. You can still save a race goal.' :
        raceDays < 42 ? 'A faster target needs a recent hard result of at least 10 km from an upload or a benchmark.' :
          'Less than eight weeks remain. Without a time trial, speed work reviews go at most 4 seconds per km faster.'}</p>}
    <TrainingOutlookBanner privatePlan={data.plan} displayUnits={units} onTrain={raceDays >= 28 ? refreshTraining : undefined} key={`outlook-${data.planId}`} planId={data.planId} marathon={Math.abs(data.plan.race.distanceKm - 42.195) <= 0.1} progression={data.consent.assistantAccess} raceAim={data.raceAim} raceAimVerdict={data.raceAimVerdict} outlook={data.outlook} training={data.importedTraining} inPlan={controls} onManageEvidence={controls ? () => setResultsRequest(value => value + 1) : onManageEvidence} />
    {Math.abs(data.plan.race.distanceKm - 42.195) <= 0.1 && <UpcomingPaces plan={data.plan} today={today} units={units} />}
    {paceNotice?.planId === data.planId && paceNotice.revision === data.revisions[0]?.id &&
      <p role="status">Speed work updated. Your race target and easy paces stayed the same.</p>}
    {data.timeTrial && <section className="training-outlook" aria-label="Time trial result">
      <h3>Time trial · {formatDate(data.timeTrial.date)}</h3>
      <p>{formatDistance(data.timeTrial.distanceKm, units)} in <strong>{formatDuration(data.timeTrial.elapsedSeconds)}</strong></p>
      {data.timeTrial.estimatedRaceSeconds != null && <p>Estimated race time <strong>{formatDuration(data.timeTrial.estimatedRaceSeconds)}</strong></p>}
      <p>{{
        WithinReach: 'Your target looks within reach.',
        Stretch: 'Your target is a stretch right now.',
        Beyond: 'Your target looks out of reach for now.',
        NotAssessed: 'More evidence is needed to judge your target.',
      }[data.timeTrial.reach]}</p>
      {data.timeTrial.fasterPacesHeld && <p>Your time counts. Faster paces can wait while you recover.</p>}
    </section>}
    {data.paceReviewNote && <FitnessReview key={JSON.stringify([data.planId, data.plan.goalTime, data.paceReview, data.revisions[0]?.id])}
      data={data} pilot={pilot} units={units} onPlanChanged={onPlanChanged} onSaved={next => setPaceNotice({ planId: next.planId, revision: next.revisions[0]?.id })} />}
    {proposal && <AssistantProposal key={proposal} proposal={proposal} pilot={pilot} units={units} onPlanChanged={onPlanChanged} onDone={message => { setProposal(null); setProposalNotice(message) }} />}
    {proposalNotice && <p role="status" className="private-pilot-proposal-notice">{proposalNotice}</p>}
    {controls && <PilotControls key={`controls-${data.planId}`} resultsRequest={resultsRequest} data={data} pilot={pilot} today={today} units={units} onPlanChanged={onPlanChanged} />}
  </>
}

function FitnessReview({ data, pilot, units, onPlanChanged, onSaved }: {
  onSaved: (next: PrivateCoachPilot) => void
  data: PrivateCoachPilot; pilot: Pilot; units: Units; onPlanChanged?: (plan: TrainingPlan) => void
}) {
  const [preview, setPreview] = useState<PrivatePilotPreview | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const request = data.paceReview
  const marathon = Math.abs(data.plan.race.distanceKm - 42.195) <= 0.1
  const shift = request?.paceShiftSeconds ?? 0
  const submit = async () => {
    if (!request || busy) return
    setBusy(true)
    setError('')
    try {
      if (!preview) {
        setPreview(await pilot.run((token, signal) => api.me.privateCoachPilot.preview(token, request, signal)))
      } else {
        const saved = await pilot.run((token, signal) => api.me.privateCoachPilot.apply(token, preview.token, signal))
        if (!saved.applied || !pilot.replace(saved.context)) throw new Error('Refresh your plan to check the latest paces.')
        onSaved(saved.context)
        onPlanChanged?.(saved.context.plan)
      }
    } catch (reason) {
      if (reason instanceof ApiError && reason.status === 409) setPreview(null)
      setError(reason instanceof Error ? reason.message : 'Could not check your paces.')
    } finally { setBusy(false) }
  }
  return <section className="training-outlook" aria-label="Workout pace review">
    <h3>{request ? 'Review your speed work' : 'Your training paces'}</h3>
    <p>{data.paceReviewNote}</p>
    {request && <p>Tempo and intervals · {Math.abs(shift)} seconds per km {shift > 0 ? 'faster' : 'slower'}.</p>}
    <details>
      <summary>{marathon ? 'How your target affects each run' : 'How your paces are set'}</summary>
      <p>{marathon ? 'Your marathon target sets race pace and guides tempo and intervals. A new target alone moves tempo and intervals by up to 8 seconds per km from the original plan. A time trial or race can take them further.' :
        'Tempo and intervals follow up to three recent hard runs.'}</p>
      <p>Easy, recovery and steady long-run paces stay the same. Time trials, logged runs, gym and the last two weeks are protected.</p>
      <ul>{data.plan.paces.map(p => <li key={p.zone}>{p.zone === 'LongRun' ? 'Long run' : p.zone} · {formatPaceRange(p.fastestSecondsPerKm, p.slowestSecondsPerKm, units)}</li>)}</ul>
    </details>
    {preview && <>
      <p>Your training goal, dates and race pace stay the same.</p>
      <PlanDifference before={preview.before} proposed={preview.proposed} units={units} />
      <button type="button" className="link-button" disabled={busy} onClick={() => setPreview(null)}>Keep current paces</button>
    </>}
    {request && <button type="button" className="button" disabled={busy} onClick={() => void submit()}>
      {busy ? 'Checking…' : preview ? 'Apply reviewed paces' : 'Preview new paces'}
    </button>}
    {error && <p role="alert">{error}</p>}
  </section>
}

function PilotControls({ data, pilot, today, units, onPlanChanged, resultsRequest }: { resultsRequest: number; data: PrivateCoachPilot; pilot: Pilot; today: string; units: Units; onPlanChanged?: (plan: TrainingPlan) => void }) {
  const controlsRef = useRef<HTMLDetailsElement>(null)
  const resultsRef = useRef<HTMLDetailsElement>(null)
  const evidenceRef = useRef<HTMLDetailsElement>(null)
  const dateRef = useRef<HTMLInputElement>(null)
  useEffect(() => {
    if (!resultsRequest) return
    if (controlsRef.current) controlsRef.current.open = true
    if (evidenceRef.current) {
      evidenceRef.current.open = true
      evidenceRef.current.querySelector<HTMLElement>('h3')?.focus()
    } else {
      if (resultsRef.current) resultsRef.current.open = true
      dateRef.current?.focus()
    }
  }, [resultsRequest])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  // Each confirmation shows next to what changed, not at the foot of the controls where it scrolls out of sight.
  const [notice, setNotice] = useState<{ text: string; at: 'permissions' | 'results' | 'evidence' | 'change' } | null>(null)
  const saved = (at: 'permissions' | 'results' | 'evidence' | 'change') => notice?.at === at && <p role="status" className="private-pilot-saved">{notice.text}</p>
  const [pendingConsent, setPendingConsent] = useState<PrivatePilotConsent | null>(null)
  const permissions = pendingConsent ?? data.consent
  const [server, setServer] = useState<{ resource: string | null; weeks: number | null } | null>(null)
  const [preview, setPreview] = useState<PrivatePilotPreview | null>(null)
  const [change, setChange] = useState<PrivatePilotChange>({ kind: 'EaseWeek', reason: '' })
  const [result, setResult] = useState({ date: '', distance: '', elapsed: '', effort: '', kind: 'Benchmark' as 'Benchmark' | 'Race' })
  const revision = data.revisions.find(item => !item.undoes && !data.revisions.some(undo => undo.undoes === item.id))
  const date = new Date(`${today}T00:00:00Z`)
  const day = (offset: number) => { const next = new Date(date); next.setUTCDate(next.getUTCDate() + offset); return next.toISOString().slice(0, 10) }
  const monday = day(-((date.getUTCDay() + 6) % 7))
  const nextMonday = new Date(`${monday}T00:00:00Z`)
  nextMonday.setUTCDate(nextMonday.getUTCDate() + 7)
  const taper = new Date(`${data.plan.race.date}T00:00:00Z`)
  taper.setUTCDate(taper.getUTCDate() - 14)
  const taperStart = taper.toISOString().slice(0, 10)
  const beforeTaper = today < taperStart
  const benchmarks = data.benchmarks.filter(item => item.effort >= 8 && item.distanceKm >= 3 && item.distanceKm <= 42.195 && item.date >= day(-42) && item.date <= today)
  const sessions = data.plan.weeks.flatMap(week => week.sessions).filter(session => beforeTaper &&
    session.date > today && session.date < day(14) && session.date < taperStart && session.prescriptionId &&
    session.type !== 'Strength' && session.type !== 'Race' &&
    ((session.targetRpe ?? 0) >= 7 || !['Easy', 'Recovery', 'EasyWithStrides', 'Shakeout'].includes(session.type)))
  const weeks = data.plan.weeks.filter(week => beforeTaper &&
    [monday, nextMonday.toISOString().slice(0, 10)].includes(week.startDate) &&
    week.sessions.some(session => session.date > today && session.date < taperStart && session.type !== 'Strength' && session.type !== 'Race'))

  const accept = (next: PrivateCoachPilot) => {
    if (!pilot.replace(next)) throw new Error('Your current plan changed. Reload the training outlook before continuing.')
    onPlanChanged?.(next.plan)
  }
  const perform = async (operation: () => Promise<void>) => {
    if (busy) return
    setBusy(true); setError(null); setNotice(null)
    try { await operation() }
    catch (reason) { if (pilot.isCurrent() && !(reason instanceof DOMException && reason.name === 'AbortError')) setError(reason instanceof Error ? reason.message : 'That change could not be saved. Please try again.') }
    finally { if (pilot.isCurrent()) setBusy(false) }
  }
  const editChange = (next: Partial<PrivatePilotChange>) => { setChange(value => ({ ...value, ...next })); setPreview(null); setNotice(null) }
  const coachingPackage = (download: boolean) => void perform(async () => {
    setServer(null)
    const result = await pilot.run((token, signal) => api.me.privateCoachPilot.assistantPackage(token, signal))
    if (!pilot.isCurrent() || result.context.planId !== data.planId) return
    setServer({ resource: result.resource, weeks: result.context.garminWeeks?.length ?? null })
    if (!download) return
    const url = URL.createObjectURL(new Blob([JSON.stringify(result.context, null, 2)], { type: 'application/json' }))
    const link = document.createElement('a')
    link.href = url
    link.download = 'taperday-coaching.json'
    document.body.appendChild(link)
    link.click()
    link.remove()
    window.setTimeout(() => URL.revokeObjectURL(url), 30000)
  })
  const consent = (assistantAccess: boolean) => {
    if (busy) return
    const requested = { assistantAccess, autoEase: false }
    setServer(null); setPreview(null); setPendingConsent(requested)
    void perform(async () => {
      try {
        const next = await pilot.run((token, signal) => api.me.privateCoachPilot.consent(token, requested, signal))
        accept(next)
        const changed = `Assistant access is ${requested.assistantAccess ? 'on' : 'off'}.`
        setNotice({ text: `Saved. ${changed}`, at: 'permissions' })
      } finally { if (pilot.isCurrent()) setPendingConsent(null) }
    })
  }
  const addResult = () => void perform(async () => {
    const elapsedSeconds = parseTimeSpan(result.elapsed)
    if (!elapsedSeconds || !result.date || !Number.isFinite(Number(result.distance)) || Number(result.distance) < 1 || Number(result.distance) > 60 || !Number.isInteger(Number(result.effort)) || Number(result.effort) < 8 || Number(result.effort) > 10) throw new Error('Enter a date, distance (1–60 km), elapsed time (HH:MM:SS) and hard effort (8–10).')
    const next = await pilot.run((token, signal) => api.me.privateCoachPilot.addBenchmark(token, { date: result.date, distanceKm: Number(result.distance), elapsedSeconds, effort: Number(result.effort), kind: result.kind }, signal))
    accept(next); setPreview(null); setResult({ date: '', distance: '', elapsed: '', effort: '', kind: 'Benchmark' }); setNotice({ text: next.outlook.status === 'Estimate' ? 'Saved. Your outlook has been recalculated.' : 'Saved. More evidence is needed for an estimate; see the guidance above.', at: 'results' })
  })
  const loadPreview = () => void perform(async () => {
    setPreview(null)
    const request: PrivatePilotChange = { kind: change.kind, reason: change.reason.trim(),
      ...(change.kind === 'EaseWeek' ? { weekStart: change.weekStart ?? weeks[0]?.startDate } : {}),
      ...(change.kind === 'EaseSession' ? { sessionId: change.sessionId ?? sessions[0]?.prescriptionId } : {}),
      ...(change.kind === 'CalibratePaces' ? { paceShiftSeconds: change.paceShiftSeconds, benchmarkId: change.benchmarkId ?? benchmarks[0]?.id } : {}),
    }
    if (!request.reason) throw new Error('Add a reason for this change.')
    setPreview(await pilot.run((token, signal) => api.me.privateCoachPilot.preview(token, request, signal)))
  })
  const apply = () => void perform(async () => {
    if (!preview) return
    try {
      const saved = await pilot.run((token, signal) => api.me.privateCoachPilot.apply(token, preview.token, signal))
      accept(saved.context); setPreview(null); setNotice({ text: saved.message, at: 'change' })
    } catch (reason) { if (reason instanceof ApiError && reason.status >= 400 && reason.status < 500) setPreview(null); throw reason }
  })

  return <details ref={controlsRef} className="disclosure private-pilot-controls">
    <summary>Private coach controls</summary>
    <p className="field-help">A private pilot for your current plan. The outlook automatically reviews your available recordings and your own effort feedback. Provider data is only available when the service can read it; a missing source is not evidence of a missed run.</p>
    <fieldset disabled={busy} className="private-pilot-permissions"><legend>Permissions</legend>
      <p className="field-help">If background AI is configured, Taperday may send two weeks of numeric Garmin training and recovery summaries to the AI provider named in Coach status to review a proposed marathon change. You decide whether to apply it on Home.</p>
      <label><input type="checkbox" checked={permissions.assistantAccess} onChange={event => consent(event.target.checked)} /> Allow assistant access to this private coaching context</label>
      <p className="field-help">Reviews run automatically. Every change to your paces, sessions or distance needs your acceptance. Assistant access is read and preview only, and you can withdraw it at any time. Synced Strava evidence stays in Taperday and is not included in assistant access.</p>
    </fieldset>
    {saved('permissions')}
    {data.consent.assistantAccess && !pendingConsent && <details className="private-pilot-section">
      <summary>Use with ChatGPT</summary>
      <p className="field-help">Share your plan, check-ins, benchmarks and direct uploads. If enabled for your account, this includes Garmin training, heart rate and sleep summaries. Synced Strava runs are excluded.</p>
      <button type="button" disabled={busy} onClick={() => coachingPackage(false)}>Check coaching setup</button>
      {server && <div role="status">
        {server.resource ? <p style={{ overflowWrap: 'anywhere' }}>Configured MCP URL: <code>{server.resource}</code>. In ChatGPT web, add a custom MCP server with OAuth if available. Sign in and test get_coaching_context to verify the connection.</p>
          : <p>The MCP server is disabled. You can still download a snapshot.</p>}
        <p>{server.weeks === null ? 'Garmin sharing is off.' : 'Garmin weekly summaries available: ' + server.weeks}</p>
      </div>}
      <p className="field-help">For a one-time review, download and inspect the private JSON before attaching it to a chat. Revoking access cannot recall copies.</p>
      <button type="button" disabled={busy} onClick={() => coachingPackage(true)}>Download coaching snapshot</button>
    </details>}
    {data.importedTraining && <details ref={evidenceRef} className="private-pilot-section"><summary>Recent training and recorded efforts ({data.importedTraining.runs})</summary>
      <ImportedTrainingEvidence training={data.importedTraining} units={units} busy={busy}
        onFeedback={(activityId, hardEffort, effort) => void perform(async () => {
          const next = await pilot.run((token, signal) => api.me.privateCoachPilot.recordingFeedback(token, { activityId, hardEffort, effort }, signal))
          if (!pilot.replace(next)) return
          setNotice({ text: 'Your judgement is saved. The outlook was recalculated; your plan is unchanged.', at: 'evidence' })
        })}
        onClear={activityId => void perform(async () => {
          const next = await pilot.run((token, signal) => api.me.privateCoachPilot.removeRecordingFeedback(token, activityId, signal))
          if (!pilot.replace(next)) return
          setNotice({ text: 'Your classification was cleared. The outlook was recalculated; your plan is unchanged.', at: 'evidence' })
        })} />
      {saved('evidence')}
    </details>}
    <details ref={resultsRef} className="private-pilot-section"><summary>Timed races and benchmarks ({data.benchmarks.length})</summary>
      <p className="field-help">Optional manual fallback for a result that is not in your available recordings. Record the measured hard block’s elapsed time. Keep warm-up and cool-down outside that time. Use a hard effort of 8–10 out of 10; easy runs do not establish race fitness. {data.outlook.evidenceRequirement ?? 'The outlook needs recent timed evidence appropriate to your race distance.'}</p>
      {data.benchmarks.length > 0 && <ul className="private-pilot-results">{data.benchmarks.map(item => <li key={item.id}><span>{formatDate(item.date)} · {item.kind === 'Race' ? 'Race' : 'Benchmark'} · {formatDistance(item.distanceKm, units)} · {formatDuration(item.elapsedSeconds)} elapsed · Effort {item.effort}/10</span><button type="button" className="link-button" disabled={busy} aria-label={`Remove ${item.kind.toLowerCase()} on ${formatDate(item.date)}`} onClick={() => void perform(async () => { accept(await pilot.run((token, signal) => api.me.privateCoachPilot.removeBenchmark(token, item.id, signal))); setPreview(null); setNotice({ text: 'Timed result removed.', at: 'results' }) })}>Remove</button></li>)}</ul>}
      <form onSubmit={event => { event.preventDefault(); addResult() }}>
        <fieldset disabled={busy} className="private-pilot-form"><legend>Add a timed result</legend>
          <label>Date<input ref={dateRef} type="date" required max={today} value={result.date} onChange={event => setResult(value => ({ ...value, date: event.target.value }))} /></label>
          <label>Distance (km)<input type="number" required min="1" max="60" step="0.01" value={result.distance} onChange={event => setResult(value => ({ ...value, distance: event.target.value }))} /></label>
          <label>Elapsed time (HH:MM:SS)<input type="text" required inputMode="numeric" placeholder="00:00:00" value={result.elapsed} onChange={event => setResult(value => ({ ...value, elapsed: event.target.value }))} /></label>
          <label>Hard effort (8–10)<input type="number" required min="8" max="10" step="1" value={result.effort} onChange={event => setResult(value => ({ ...value, effort: event.target.value }))} /></label>
          <label>Result kind<select value={result.kind} onChange={event => setResult(value => ({ ...value, kind: event.target.value as 'Benchmark' | 'Race' }))}><option value="Benchmark">Hard benchmark</option><option value="Race">Timed race</option></select></label>
          <button type="submit" className="button button-quiet">Save timed result</button>
        </fieldset>
      </form>
      {saved('results')}
    </details>
    <details className="private-pilot-section"><summary>Review a plan change</summary>
      {!beforeTaper && <p className="field-help">The pilot keeps the last 14 days before your race unchanged.</p>}
      <form onSubmit={event => { event.preventDefault(); loadPreview() }}>
        <fieldset disabled={busy} className="private-pilot-form"><legend>Preview first, then choose Apply</legend>
          <label>Change<select value={change.kind} onChange={event => { setChange({ kind: event.target.value as PrivatePilotChange['kind'], reason: change.reason }); setPreview(null) }}><option value="EaseWeek">Ease a week</option><option value="EaseSession">Ease one session</option><option value="CalibratePaces">Calibrate training paces</option></select></label>
          {change.kind === 'EaseWeek' && <label>Week<select value={change.weekStart ?? weeks[0]?.startDate ?? ''} onChange={event => editChange({ weekStart: event.target.value })}>{weeks.map(week => <option key={week.startDate} value={week.startDate}>Week of {formatDate(week.startDate)}</option>)}</select></label>}
          {change.kind === 'EaseSession' && <label>Session<select value={change.sessionId ?? sessions[0]?.prescriptionId ?? ''} onChange={event => editChange({ sessionId: event.target.value })}>{sessions.map(session => <option key={session.prescriptionId} value={session.prescriptionId!}>{formatDate(session.date)} · {session.title}</option>)}</select></label>}
          {change.kind === 'CalibratePaces' && <><label>Timed evidence<select value={change.benchmarkId ?? benchmarks[0]?.id ?? ''} onChange={event => editChange({ benchmarkId: event.target.value })}><option value="" disabled>Choose a recorded result</option>{benchmarks.map(item => <option key={item.id} value={item.id}>{formatDate(item.date)} · {formatDistance(item.distanceKm, units)} in {formatDuration(item.elapsedSeconds)}</option>)}</select></label><label>Pace change (seconds per km)<input type="number" required min="-8" max="8" step="1" value={change.paceShiftSeconds ?? ''} onChange={event => editChange({ paceShiftSeconds: event.target.value === '' ? undefined : Number(event.target.value) })} /></label><p className="field-help">Positive is quicker; negative is slower. Choose a hard result of at least 3 km from the last 42 days. The service checks which direction and amount that result supports.</p></>}
          <label className="private-pilot-wide">Reason<input type="text" required maxLength={280} value={change.reason} onChange={event => editChange({ reason: event.target.value })} /></label>
          <button type="submit" className="button button-quiet" disabled={change.kind === 'CalibratePaces' && !benchmarks.length || !beforeTaper || change.kind === 'EaseWeek' && !weeks.length || change.kind === 'EaseSession' && !sessions.length}>Preview change</button>
        </fieldset>
      </form>
      {saved('change')}
      {preview && <section className="private-pilot-preview" aria-label="Plan change preview"><h3>Review before applying</h3><p>{preview.summary}</p><p><strong>Reason:</strong> {preview.reason}</p>{preview.reviewRequired && <p>Your approval is required for every plan change.</p>}<PlanDifference before={preview.before} proposed={preview.proposed} units={units} /><button type="button" className="button" disabled={busy} onClick={apply}>Apply reviewed change</button><button type="button" className="button button-quiet" disabled={busy} onClick={() => setPreview(null)}>Cancel preview</button></section>}
    </details>
    {data.revisions.length > 0 && <details className="private-pilot-section"><summary>Coach change history ({data.revisions.length})</summary>
      <ol className="private-pilot-history">{data.revisions.slice(0, 50).map(item => <li key={item.id}>
        <p><time dateTime={item.at}>{formatDate(item.at.slice(0, 10))}</time> · {item.automatic ? 'Automatic review' : item.assistant ? 'Assistant' : 'You'}{item.undoes ? ' · Undo' : ''}</p>
        <p>{item.reason}</p>
      </li>)}</ol>
    </details>}
    {revision && <div className="private-pilot-undo"><p>Latest change: {revision.reason}</p><button type="button" className="button button-quiet" disabled={busy} onClick={() => void perform(async () => { const saved = await pilot.run((token, signal) => api.me.privateCoachPilot.undo(token, revision.id, signal)); accept(saved.context); setPreview(null); setNotice({ text: saved.message, at: 'change' }) })}>Undo latest coach change</button></div>}
    {busy && <p role="status">Saving or checking your private plan…</p>}
    {error && <p role="alert" className="private-pilot-error">{error}</p>}
  </details>
}

/** Opened from an assistant's review link. Showing it changes nothing; only the owner's Apply does. */
function AssistantProposal({ proposal, pilot, units, onPlanChanged, onDone }: {
  proposal: string; pilot: Pilot; units: Units; onPlanChanged?: (plan: TrainingPlan) => void; onDone: (message: string | null) => void
}) {
  const { run, replace, isCurrent } = pilot
  const [preview, setPreview] = useState<PrivatePilotPreview | null>(null)
  const [busy, setBusy] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const explain = (reason: unknown) => reason instanceof ApiError && reason.code === 'pilot_proposal_applied' ? 'This change is already in your plan.'
    : reason instanceof ApiError && reason.status === 409 ? 'This suggestion has expired, or your plan has changed since it was made. Ask your assistant for a new one.'
    : reason instanceof Error ? reason.message : 'This suggestion could not be opened. Please try again.'

  useEffect(() => {
    let live = true
    run((token, signal) => api.me.privateCoachPilot.review(token, proposal, signal))
      .then(next => { if (live) setPreview(next) })
      .catch(reason => {
        if (!live || reason instanceof DOMException && reason.name === 'AbortError') return
        if (reason instanceof ApiError && reason.status >= 400 && reason.status < 500) clearPilotProposal()
        setError(explain(reason))
      })
      .finally(() => { if (live) setBusy(false) })
    return () => { live = false }
  }, [proposal, run])

  const apply = async () => {
    if (!preview || busy) return
    setBusy(true); setError(null)
    try {
      const saved = await run((token, signal) => api.me.privateCoachPilot.apply(token, preview.token, signal))
      clearPilotProposal()
      if (replace(saved.context)) onPlanChanged?.(saved.context.plan)
      onDone(saved.message)
    } catch (reason) {
      if (!isCurrent() || reason instanceof DOMException && reason.name === 'AbortError') return
      if (reason instanceof ApiError && reason.status >= 400 && reason.status < 500) { clearPilotProposal(); setPreview(null) }
      setError(explain(reason))
    } finally { if (isCurrent()) setBusy(false) }
  }
  const dismiss = () => { clearPilotProposal(); onDone(null) }

  return <section className="panel private-pilot-proposal" aria-label="Suggested plan change">
    <h2 className="home-card-heading">Suggested plan change</h2>
    {busy && !preview && <p role="status">Checking the suggestion against your current plan…</p>}
    {preview && <>
      <p>{preview.fromAssistant ? 'Your assistant suggested this change. Nothing changes until you choose Apply.' : 'Nothing changes until you choose Apply.'}</p>
      <p>{preview.summary}</p>
      <p><strong>Reason:</strong> {preview.reason}</p>
      <PlanDifference before={preview.before} proposed={preview.proposed} units={units} />
      <div className="private-pilot-proposal-actions">
        <button type="button" className="button" disabled={busy} onClick={() => void apply()}>Apply this change</button>
        <button type="button" className="button button-quiet" disabled={busy} onClick={dismiss}>Not now</button>
      </div>
    </>}
    {error && <><p role="alert" className="private-pilot-error">{error}</p>{!preview && <button type="button" className="button button-quiet" onClick={dismiss}>Close</button>}</>}
  </section>
}

function PlanDifference({ before, proposed, units }: { before: TrainingPlan; proposed: TrainingPlan; units: Units }) {
  const original = before.weeks.flatMap(week => week.sessions)
  const changed = proposed.weeks.flatMap(week => week.sessions).flatMap(session => {
    const previous = original.find(item => session.prescriptionId ? item.prescriptionId === session.prescriptionId : item.date === session.date && item.type === session.type)
    return previous && JSON.stringify(previous) !== JSON.stringify(session) ? [{ previous, session }] : []
  })
  const paceChanges = proposed.paces.filter(pace => { const old = before.paces.find(item => item.zone === pace.zone); return old && (old.fastestSecondsPerKm !== pace.fastestSecondsPerKm || old.slowestSecondsPerKm !== pace.slowestSecondsPerKm) })
  return <div className="private-pilot-difference">{changed.map(({ previous, session }) => <article key={session.prescriptionId ?? `${session.date}|${session.type}`}><h4>{formatDate(session.date)} · {session.title}</h4><dl><dt>Before</dt><dd>{previous.title} · {formatDistance(previous.distanceKm, units)}<p>{previous.detail}</p></dd><dt>After</dt><dd>{session.title} · {formatDistance(session.distanceKm, units)}<p>{session.detail}</p></dd></dl></article>)}{paceChanges.map(pace => { const old = before.paces.find(item => item.zone === pace.zone)!; return <p key={pace.zone}><strong>{pace.zone}</strong>: Before {formatPaceRange(old.fastestSecondsPerKm, old.slowestSecondsPerKm, units)} → After {formatPaceRange(pace.fastestSecondsPerKm, pace.slowestSecondsPerKm, units)}</p> })}{changed.length === 0 && paceChanges.length === 0 && <p>No training sessions or pace ranges differ in this preview.</p>}</div>
}
