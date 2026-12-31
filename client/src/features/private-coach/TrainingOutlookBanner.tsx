import { TrainingChange } from './TrainingChange'
import { trainingChanges, type Update } from './training-changes'
import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import { type Units, formatDistance, formatPace, formatPaceRange, formatDate, formatDuration, parseTimeSpan, toTimeSpan } from '../../lib/format'
import { count } from '../../lib/plural'
import type { RaceAimPreview, TrainingPlan, GoalReview, GoalVerdict, PrivateTrainingOutlook, PrivateTrainingSnapshot } from '../../lib/types'
import { PHASES, ZONES } from '../plan/copy'
import { PoweredByStrava } from '../sync/StravaBrand'
import './training-outlook.css'

const GOAL_READ: Record<GoalVerdict, string> = {
  NotAssessed: 'Goal not assessed',
  AheadOfGoal: 'Estimate ahead of goal',
  OnTrack: 'Goal looks realistic',
  Stretch: 'Goal is a stretch',
  AtRisk: 'Goal is at risk',
}

/** The dream finish against the same estimate. Nothing is said when the estimate can't judge a goal. */
const AIM_READ: Record<GoalVerdict, string> = {
  NotAssessed: '',
  AheadOfGoal: 'you’re already quicker than this',
  OnTrack: 'on track',
  Stretch: 'a stretch right now',
  AtRisk: 'beyond your current form',
}

function validSeconds(value: number | null | undefined): value is number {
  return typeof value === 'number' && Number.isFinite(value) && value > 0
}

function resultDate(value: string | null | undefined): string | null {
  if (!value || !/^\d{4}-\d{2}-\d{2}$/.test(value)) return null
  const parsed = new Date(`${value}T00:00:00Z`)
  return Number.isFinite(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value ? value : null
}

/** A current estimate and the runner's chosen goal are separate facts. No timed evidence means no estimate. */
type StandardPlan = { marathonDate?: string; units?: Units; today: string; applied: () => void }

export function TrainingOutlookBanner({ privatePlan, displayUnits, standard, onTrain, marathon = false, progression = false, planId, raceAim = null, raceAimVerdict = 'NotAssessed', outlook, training, onManageEvidence, inPlan = false }: { standard?: StandardPlan; privatePlan?: TrainingPlan; displayUnits?: Units; onTrain?: () => Promise<TrainingPlan | void>; marathon?: boolean; progression?: boolean; planId?: string; raceAim?: string | null; raceAimVerdict?: GoalVerdict; outlook: PrivateTrainingOutlook; training?: PrivateTrainingSnapshot | null; onManageEvidence?: () => void; inPlan?: boolean }) {
  const headingId = useId()
  const hasEstimate = outlook.status === 'Estimate' && outlook.evidenceCount > 0 &&
    validSeconds(outlook.lowerSeconds) && validSeconds(outlook.upperSeconds) && validSeconds(outlook.centralSeconds) &&
    outlook.lowerSeconds <= outlook.centralSeconds && outlook.centralSeconds <= outlook.upperSeconds
  const date = resultDate(outlook.latestResultDate)
  const range = hasEstimate ? `${formatDuration(outlook.lowerSeconds!)}–${formatDuration(outlook.upperSeconds!)}` : null

  return <section className="training-outlook" aria-labelledby={headingId}>
    <div className="training-outlook-main">
      <div>
        <h2 id={headingId}>Your training outlook</h2>
        {hasEstimate ? <><p className="training-outlook-estimate"><span>{outlook.projectionOnly ? 'Provisional speed projection' : 'Current estimate'}</span><strong>About {formatDuration(outlook.centralSeconds!)}</strong></p><p className="training-outlook-range">Planning range {range}</p></> :
          <p className="training-outlook-empty">No current race-time estimate yet</p>}
      </div>
      <div className="training-outlook-goal">
        {planId ? <RaceAim privatePlan={privatePlan} displayUnits={displayUnits} standard={standard} onTrain={onTrain} marathon={marathon} progression={progression} trainingSeconds={outlook.goalSeconds} estimate={hasEstimate && !outlook.projectionOnly ? outlook : null} planId={planId} aim={raceAim} verdict={raceAimVerdict} target={formatDuration(outlook.goalSeconds)} /> : <p>Goal <strong>{formatDuration(outlook.goalSeconds)}</strong></p>}
        {hasEstimate && <p>{outlook.projectionOnly ? 'Race-distance readiness is uncertain' : planId ? `Training target · ${GOAL_READ[outlook.goalVerdict]}` : GOAL_READ[outlook.goalVerdict]}</p>}
      </div>
    </div>
    <p className="training-outlook-evidence">
      {hasEstimate ? `${outlook.confidence === 'Unknown' ? 'Confidence unknown' : `${outlook.confidence} confidence`} · ${count(outlook.evidenceCount, 'timed result')}` : 'Not enough timed evidence for an estimate'}
      {hasEstimate && date && <> · Latest result <time dateTime={date}>{formatDate(date, 'dayMonth')} {formatDate(date, 'year')}</time></>}
    </p>
    {training && training.runs > 0 && <p className="training-outlook-evidence">{training.runs} runs · Longest {training.longestRunKm} km · {training.completeWeeks ? `Typical week ${training.typicalWeeklyKm} km` : 'Building weekly history'}</p>}
    {training && training.stravaRuns > 0 && <PoweredByStrava />}
    {!training && !hasEstimate && outlook.evidenceRequirement && <p className="training-outlook-evidence">{outlook.evidenceRequirement}</p>}
    <details className="training-outlook-why">
      <summary>Why this outlook</summary>
    {training && <p className="training-outlook-evidence">Reviewed {count(training.runs, 'available run')} · {training.qualityRuns} with assessed work. Training changes need your approval.</p>}
    {training && !hasEstimate && outlook.evidenceRequirement && <p className="training-outlook-evidence">{outlook.evidenceRequirement}</p>}


      {outlook.summary && <p>{outlook.summary}</p>}
      {outlook.reasons.length > 0 && <ul>{outlook.reasons.map((reason, index) => <li key={`${index}-${reason}`}>{reason}</li>)}</ul>}
    </details>
    {(training || !hasEstimate) && onManageEvidence && <button type="button" className="link-button" onClick={onManageEvidence}>{training ? inPlan ? 'Review run evidence' : 'Review run evidence in Plan' : inPlan ? 'Add a timed result' : 'Review timed evidence in Plan'}</button>}
  </section>
}

/** The finish the runner dreams of, saved with their plan so every device shows it. Training follows its own target. */
// Match PrivateTrainingOutlook.CompareGoal while the newly saved aim is ahead of the parent snapshot.
function editedVerdict(seconds: number | null, estimate: PrivateTrainingOutlook | null): GoalVerdict {
  if (!seconds || !estimate || estimate.lowerSeconds == null || estimate.centralSeconds == null || estimate.upperSeconds == null) return 'NotAssessed'
  if (seconds < estimate.lowerSeconds) return 'AtRisk'
  if (seconds < estimate.centralSeconds) return 'Stretch'
  return seconds <= estimate.upperSeconds ? 'OnTrack' : 'AheadOfGoal'
}

export function RaceAim({ privatePlan, displayUnits, standard, onTrain, marathon, progression, trainingSeconds, planId, aim: saved, verdict, target, estimate }: { standard?: StandardPlan; privatePlan?: TrainingPlan; displayUnits?: Units; onTrain?: () => Promise<TrainingPlan | void>; marathon: boolean; progression: boolean; trainingSeconds: number; estimate: PrivateTrainingOutlook | null; planId: string; aim: string | null; verdict: GoalVerdict; target: string }) {
  const auth = useAuth()
  const [goalOnly, setGoalOnly] = useState(false)
  const [update, setUpdate] = useState<Update | null>(null)
  const [visible, setVisible] = useState(false)
  const dismiss = useCallback(() => setVisible(false), [])
  const [draft, setDraft] = useState(() => bounded((saved && parseTimeSpan(saved)) || trainingSeconds))
  const [aim, setAim] = useState(saved)
  const [lastSaved, setLastSaved] = useState(saved)
  const [problem, setProblem] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  if (saved !== lastSaved) { setLastSaved(saved); setAim(saved); setDraft(bounded((saved && parseTimeSpan(saved)) || trainingSeconds)) }
  const seconds = aim ? parseTimeSpan(aim) : null
  const label = AIM_READ[aim === saved ? verdict : editedVerdict(seconds, estimate)]
  const text = seconds ? formatDuration(seconds) : ''

  const next = seconds && seconds > 7200 && seconds <= trainingSeconds && trainingSeconds <= 25200 ? Math.max(trainingSeconds - 300, seconds - 1) : null
  const hours = Math.floor(draft / 3600)
  const minutes = Math.floor(draft / 60) % 60
  const secs = draft % 60

  const generation = useRef(0)
  const [proposal, setProposal] = useState<{ draft: number; current?: string; from: number; id: string; result: RaceAimPreview } | null>(null)
  // The plan is fetched again every minute. Only a plan that really changed makes the preview out of date.
  const current = useMemo(() => JSON.stringify(privatePlan), [privatePlan])
  const proposed = proposal?.draft === draft && proposal.current === current && proposal.from === trainingSeconds && proposal.id === planId ? proposal.result : null
  const changes = proposed && privatePlan ? trainingChanges(privatePlan, proposed.plan, displayUnits ?? 'km').changed : []
  const previewPanel = useRef<HTMLElement>(null)
  useEffect(() => {
    if (proposed) previewPanel.current?.focus()
  }, [proposed])
  function resetPreview() {
    generation.current++
    setProposal(null)
    setReview(null)
    setProblem(null)
  }
  const [review, setReview] = useState<GoalReview | null>(null)
  const preview = review?.suggestedGoal && parseTimeSpan(review.suggestedGoal) === draft - 1 ? review : null
  // The estimate on screen, offered as a start for the runner's own choice. Nothing is saved until they confirm it.
  const suggested = estimate?.centralSeconds ? Math.floor(estimate.centralSeconds) + 1 : null
  const units = standard?.units ?? 'km'
  const ambitious = !!estimate?.lowerSeconds && draft - 1 < estimate.lowerSeconds
  const daysLeft = standard?.marathonDate ? (Date.parse(standard.marathonDate) - Date.parse(standard.today)) / 86400000 : Infinity
  const faster = draft - 1 < trainingSeconds
  const reviewSlower = estimate?.reviewSlowerGoal && (estimate.centralSeconds ?? 0) > trainingSeconds
  const canTrain = (!!standard && (!faster || daysLeft >= 28)) || marathon && onTrain && draft > 7200 && draft <= 25200 && draft - 1 !== trainingSeconds
  const pace = Math.floor((draft - 1) / 42.195)
  async function save(form: HTMLFormElement, value: number | null, train = false) {
    const attempt = generation.current
    setBusy(true)
    setGoalOnly(false)
    setProblem(null)
    try {
      const token = await auth.getToken()
      if (!token) throw new Error('Sign in again to save your race goal.')
      if (standard && train && value != null) {
        const result = await api.me.chosenGoal(token, planId, toTimeSpan(value), preview?.token ?? undefined).catch(async (failure: unknown) => {
          // Without a clear answer the plan may have changed all the same, so look before saying it didn't.
          if (!preview?.token || !(failure instanceof ApiError) || failure.status !== 0 && failure.status !== 409 && failure.status < 500) throw failure
          const held = await api.me.outlook(token, planId).catch(() => null)
          if (!held) throw new Error(`${failure.message} Reload to see which goal your plan has.`)
          if (held.outlook.goalSeconds === trainingSeconds) throw failure
          return null
        })
        if (!result || preview?.token) {
          form.closest('details')?.removeAttribute('open')
          standard.applied()
        } else {
          if (!result.token || !result.proposed || !result.suggestedGoal || parseTimeSpan(result.suggestedGoal) !== value - 1) throw new Error('Unable to preview this goal. Please refresh your plan.')
          setReview(result)
        }
        return
      }
      if (train && value != null && !proposed) {
        const result = await api.me.previewRaceAim(token, planId, toTimeSpan(value), toTimeSpan(trainingSeconds))
        if (attempt !== generation.current) return
        if (!result?.stamp?.trim() || !result.plan?.weeks || !Array.isArray(result.notes) || parseTimeSpan(result.plan.goalTime) !== value - 1)
          throw new Error('Could not verify the new target. Preview training again.')
        setProposal({ draft: value, current, from: trainingSeconds, id: planId, result })
        return
      }
      const pending = train && value != null && privatePlan ? { previous: trainingSeconds, target: value - 1 } : null
      setUpdate(pending)
      setVisible(!!pending)
      const result = await api.me.setRaceAim(token, planId, value == null ? null : toTimeSpan(value), train ? toTimeSpan(trainingSeconds) : undefined, train ? proposed?.stamp : undefined)
      setProposal(null)
      setGoalOnly(!train && !!privatePlan)
      setAim(result.aim)
      setDraft(bounded((result.aim && parseTimeSpan(result.aim)) || trainingSeconds))
      if (train && onTrain) {
        try {
          const next = await onTrain()
          if (pending && privatePlan) {
            if (!next || parseTimeSpan(next.goalTime) !== pending.target) throw new Error('Unverified target')
            setUpdate({ ...pending, report: trainingChanges(privatePlan, next, displayUnits ?? 'km') })
          }
        } catch {
          setUpdate(null)
          setProblem('Training saved. Reload to check the latest target and workouts.')
          return
        }
      }
      form.closest('details')?.removeAttribute('open')
    } catch (reason) {
      setUpdate(null)
      setProposal(null)
      setReview(null)
      if (!standard && train && reason instanceof ApiError && reason.status === 409) {
        setProblem('Your plan changed. Preview training again before saving.')
        return
      }
      setProblem((reason instanceof ApiError && reason.fieldErrors.chosenAim?.[0]) || (reason instanceof Error ? reason.message : 'Your race goal could not be saved.'))
    } finally { setBusy(false) }
  }

  return <>
    {goalOnly && <p role="status">{aim ? 'Race goal saved.' : 'Race goal cleared.'} Your training target and workouts are unchanged.</p>}
    {visible && update && <TrainingChange update={update} dismiss={dismiss} />}
    {!visible && update?.report && <button type="button" className="link-button" onClick={() => setVisible(true)}>Review training changes</button>}
    {text && <p aria-live="polite">Race goal <strong>Sub {text}</strong>{label ? ` · ${label}` : ''}</p>}
    <p>Training target <strong>{target}</strong></p>
    {marathon && seconds != null && <p>Goal pace <strong>{formatDuration(Math.floor((seconds - 1) / 42.195))}/km</strong> or faster</p>}
    {reviewSlower && <p>Two recent workouts were slower than planned, and your target is faster than your estimated range. Consider training for <strong>{formatDuration(estimate!.centralSeconds!)}</strong>. Your plan stays the same until you approve a change.</p>}
    {!reviewSlower && marathon && next != null && next >= 7200 && progression && <>
      <p>Next target for review <strong>{formatDuration(next)}</strong></p>
      <details><summary>How training moves up</summary>
        <p>After two strong weeks, the coach checks recovery, a timed effort of at least 10 km and a long run of at least 24 km with 30 minutes of marathon work. You approve each change to future race paces. Reviews need at least four weeks before race day.</p>
      </details>
    </>}
    <details onToggle={event => {
      if (!event.currentTarget.open) { resetPreview(); setDraft(bounded(seconds ?? trainingSeconds)) }
    }}>
      <summary>{text ? 'Edit race goal' : 'Set race goal'}</summary>
      <form onChange={resetPreview} onSubmit={event => { event.preventDefault(); void save(event.currentTarget, draft, !!canTrain) }}>
        <div className="aim-picker">
          <label>Hours<select aria-label="Hours" className="input" disabled={busy} value={hours} onChange={e => setDraft(bounded(Number(e.target.value) * 3600 + minutes * 60 + secs))}>{options(0, 30)}</select></label>
          <label>Minutes<select aria-label="Minutes" className="input" disabled={busy || hours === 30} value={minutes} onChange={e => setDraft(hours * 3600 + Number(e.target.value) * 60 + secs)}>{options(hours === 0 ? 10 : 0, hours === 30 ? 0 : 59)}</select></label>
          <label>Seconds<select aria-label="Seconds" className="input" disabled={busy || hours === 30} value={secs} onChange={e => setDraft(hours * 3600 + minutes * 60 + Number(e.target.value))}>{options(0, hours === 30 ? 0 : 59)}</select></label>
        </div>
        {faster && daysLeft < 42 && <p role="status">{daysLeft < 28 ? 'Faster training targets are locked for the last four weeks. You can save the race goal separately.' : 'With four to six weeks left, your weekly coach must support a faster target.'}</p>}
        <p aria-live="polite">Finish under {formatDuration(draft)}</p>
        {estimate && <p aria-live="polite">{ambitious ? 'This is faster than your estimated range. You can still choose it.' : draft - 1 > (estimate.upperSeconds ?? 0) ? 'This gives you more time than your current estimate.' : 'This falls within your estimated range.'}</p>}
        {(ambitious || reviewSlower) && suggested && suggested >= 600 && suggested <= 108000 && (standard || (marathon && onTrain && suggested > 7200 && suggested <= 25200)) &&
          <button className="link-button" type="button" disabled={busy} onClick={() => { resetPreview(); setDraft(suggested) }}>Use suggested time from your runs · {formatDuration(suggested - 1)}</button>}
        {standard ? preview?.proposed && <>
          <p>Training target {target} → {formatDuration(draft - 1)}</p>
          <p>Goal pace {preview.current && <>{formatPace(preview.current.goalPaceSecondsPerKm, units)} → </>}{formatPace(preview.proposed.goalPaceSecondsPerKm, units)}</p>
          <ul>{preview.proposed.paces.map(p => <li key={p.zone}>{ZONES[p.zone].name} · {formatPaceRange(p.fastestSecondsPerKm, p.slowestSecondsPerKm, units)}</li>)}</ul>
          <details><summary>Review remaining weeks</summary>
            <ul>{preview.proposed.weeks.filter(w => new Date(w.startDate).getTime() + 604800000 > Date.parse(standard.today)).map(w => {
              const previous = preview.current?.weeks.find(old => old.startDate === w.startDate)
              return <li key={w.startDate}>Week {w.number} · {PHASES[w.phase]} · {previous && previous.plannedKm !== w.plannedKm && <>{formatDistance(previous.plannedKm, units)} → </>}{formatDistance(w.plannedKm, units)}</li>
            })}</ul>
          </details>
        </> : canTrain ? <>
          <p>Training target <strong>{target} → {formatDuration(draft - 1)}</strong></p>
          {proposed ? <section tabIndex={-1} ref={previewPanel} aria-label="Training preview" style={{ overflowWrap: 'anywhere' }}>
            <p role="status">{changes.length ? count(changes.length, 'workout') + ' with new pace targets' : 'No individual workout pace changes found.'} Nothing saved yet.</p>
            {proposed.notes.map((note, index) => <p key={index}>{note}</p>)}
            {changes.length > 0 && <ul aria-label="Changed workouts">{changes.map(run => <li key={run.id}>
              <strong>{formatDate(run.date)} · {run.title}</strong><br />
              From {run.from}<br />To {run.to}
            </li>)}</ul>}
          </section> : <p>Goal pace {formatDuration(pace)}/km. Preview race, tempo and interval changes before saving.</p>}
        </> : <p>Saving the goal alone keeps your current workouts.</p>}
        <button className="button" type="submit" disabled={busy}>{busy ? 'Working…' : canTrain && !(standard ? preview : proposed) ? 'Preview training' : canTrain ? 'Train for this goal' : 'Save race goal'}</button>
        {canTrain && <button className="link-button" type="button" disabled={busy} onClick={event => { if (event.currentTarget.form) void save(event.currentTarget.form, draft) }}>Save goal only</button>}
        <button type="button" className="link-button" disabled={busy} onClick={e => e.currentTarget.closest('details')?.removeAttribute('open')}>Keep my current goal</button>
        {text && <button className="link-button" type="button" disabled={busy} onClick={event => { if (event.currentTarget.form) void save(event.currentTarget.form, null) }}>Clear race goal</button>}
        {problem && <p role="alert">{problem}</p>}
      </form>
    </details>
  </>
}

function bounded(value: number) {
  return Number.isFinite(value) ? Math.min(108000, Math.max(600, Math.round(value))) : 3600
}

function options(first: number, last: number) {
  return Array.from({ length: last - first + 1 }, (_, i) => <option key={first + i} value={first + i}>{String(first + i).padStart(2, '0')}</option>)
}
