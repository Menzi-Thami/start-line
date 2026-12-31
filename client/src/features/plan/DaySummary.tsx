import { RunTypeTag } from '../shared/RunTypeTag'
import { useEffect, useId, useRef, useState } from 'react'
import { formatDate, formatDistance, formatDuration, formatPace, type Units } from '../../lib/format'
import type { ActivitySummary, CheckIn, Session, TrainingPlan } from '../../lib/types'
import { AdditionalRun } from '../coaching/AdditionalRun'
import { CheckInCard } from '../coaching/CheckInCard'
import { PostRunRating } from '../coaching/PostRunRating'
import { dismissPrompt, dismissRating, ratingWasDismissed } from '../coaching/rating-dismissal'
import { RunResult } from '../coaching/RunResult'
import { ApiError } from '../../lib/api-client'
import { CHANGED_SINCE } from '../coaching/useCheckIns'
import { StravaCompletion } from '../coaching/StravaCompletion'
import { completedViaStrava } from '../coaching/strava-completion'
import { RunLog } from '../coaching/RunLog'
import type { SessionCoach } from '../coaching/useCheckIns'
import { RunSticker } from '../sharing/RunSticker'
import { withSessionDone, type DoneUpdate } from '../strength/strength-progress'
import { sessionKey } from './plan-math'
import { WorkoutCard } from './WorkoutCard'
import { WorkoutDownload } from './WorkoutDownload'
import { compareWorkoutDistance } from './workout-distance-feedback'
import { canMoveFrom } from './move-window'
import { Runner } from '../shared/Runner'
import { isStrength } from '../../lib/strength'
import { count } from '../../lib/plural'
import { promptKey, runsFromOtherDays } from '../runner-home/catch-up'
import { RanAnotherDay } from './RanAnotherDay'

interface Props {
  dedicated?: boolean
  id: string
  trigger?: HTMLButtonElement
  date: string
  today: string
  plan: TrainingPlan
  units: Units
  done: Set<string>
  onDoneChange: (update: DoneUpdate) => void
  runs?: readonly ActivitySummary[]
  coach?: SessionCoach
  canCompleteRuns: boolean
  onOpenRun?: (id: string) => void
  onClose: () => void
  /** Open strength in its own tab instead of embedding exercise controls in run details. */
  onOpenStrength?: () => void
  /** Move one of this day's runs to another day this week (Life happens), when the runner can. */
  onMove?: (date: string) => void
  /** Plan time off from this day on. */
  onPlanBreak?: (date: string) => void
  /** The runner's own saved plan, when this is one: lets an upcoming run download as a .FIT workout. */
  savedPlanId?: string | null
}

/** One date, with prescription and history kept separate. Opening it never changes completion. */
export default function DaySummary({ dedicated = false, id: panelId, trigger, date, today, plan, units, done, onDoneChange, runs, coach, canCompleteRuns, onOpenRun, onClose, onOpenStrength, onMove, onPlanBreak, savedPlanId }: Props) {
  const id = useId()
  const panelRef = useRef<HTMLElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const logRef = useRef<HTMLDivElement>(null)
  const [requestedRun, setRequestedRun] = useState<ActivitySummary>()
  // A run put on the day it was done leaves this day, so what happened to it is said by the day itself.
  const [matched, setMatched] = useState<{ session: Session; ran: string; version?: string | null } | null>(null)
  const matchedRef = useRef<HTMLParagraphElement>(null)
  useEffect(() => { if (matched) matchedRef.current?.focus({ preventScroll: true }) }, [matched])
  const [undoError, setUndoError] = useState<string | null>(null)
  // The full run log for one session (own distance and time, run type, a linked recording), opened from its rating.
  const [fullForm, setFullForm] = useState<string | null>(null)
  const [expandedRatings, setExpandedRatings] = useState<Set<string>>(() => new Set())
  const [dismissedRatings, setDismissedRatings] = useState<Set<string>>(() => new Set())
  const sessions = plan.weeks.flatMap(week => week.sessions).filter(session => session.date === date)
  const strengthSessions = sessions.filter(isStrength)
  const runSessions = sessions.filter(session => !isStrength(session))
  const entries = (coach?.entries ?? sessions.flatMap(session => { const entry = coach?.get(session); return entry ? [entry] : [] }))
    .filter(entry => entry.date === date && entry.status !== 'Skipped' && entry.sessionType !== 'Strength')
  const importsUnavailable = !!coach && runs === undefined
  const dayRuns = [...new Map((runs ?? []).filter(run => run.localDate === date && run.kind !== 'Other').map(run => [run.id, run])).values()]
  const unlinked = dayRuns.filter(run => !entries.some(entry => entry.activityId === run.id))
  // Only compare an unmatched run when there is exactly one prescribed run on the date.
  // Multiple workouts are ambiguous and must never be auto-associated by date alone.
  const singlePlannedRun = sessions.filter(session => session.type !== 'Strength').length === 1
    ? sessions.find(session => session.type !== 'Strength') : undefined
  const deviceRuns = sessions.filter(session => session.type !== 'Strength' && done.has(sessionKey(session)) && !coach?.get(session) && !completedViaStrava(session, coach))
  const completedStrength = sessions.filter(session => session.type === 'Strength' && done.has(sessionKey(session)))
  const inPlan = date >= plan.startDate && date <= plan.race.date
  const future = date > today
  // A run can move within the week Life happens works on: this week, or the first week before the plan starts.
  const movable = canMoveFrom(plan, today, date)
  const historyReady = canCompleteRuns
  const hasRecordedRun = !future && dayRuns.length > 0
  const primaryRun = hasRecordedRun && dayRuns.length === 1 ? dayRuns[0] : undefined

  const otherRuns = (session: Session) => coach ? runsFromOtherDays(plan, session, runs ?? [], coach) : []

  const close = () => {
    onClose()
    if (trigger?.isConnected && !trigger.closest('[hidden]')) trigger.focus({ preventScroll: true })
  }

  useEffect(() => {
    headingRef.current?.focus({ preventScroll: true })
    panelRef.current?.scrollIntoView?.({ block: 'nearest' })
    const dismiss = (event: Event) => {
      if (event instanceof KeyboardEvent) {
        if (event.key !== 'Escape' || event.defaultPrevented) return
        const restoreFocus = panelRef.current?.contains(document.activeElement) || document.activeElement === document.body
        onClose()
        if (restoreFocus && trigger?.isConnected && !trigger.closest('[hidden]')) trigger.focus({ preventScroll: true })
      } else if (!dedicated && event.target instanceof Element && !event.composedPath().includes(panelRef.current!) && !event.target.closest('.week-day-button, .plan-calendar-day')) {
        onClose()
      }
    }
    // Dismiss after the target's action. Removing an inline panel on pointerdown can move that target before click.
    // The original event path also keeps Save inside the panel when its form disappears after submitting.
    document.addEventListener('click', dismiss)
    document.addEventListener('keydown', dismiss)
    return () => {
      document.removeEventListener('click', dismiss)
      document.removeEventListener('keydown', dismiss)
    }
  }, [onClose, trigger, dedicated])

  const savedSession = (entry: CheckIn): Session => sessions.find(session => session.type === entry.sessionType) ?? {
    date, type: entry.sessionType, title: 'Logged run', distanceKm: entry.prescribedKm ?? 0, zone: null, detail: '', purpose: '', exercises: [], steps: [],
  }
  const openRun = (runId: string) => { if (!dedicated) onClose(); onOpenRun?.(runId) }
  const logRun = (run: ActivitySummary) => {
    setRequestedRun(run)
    requestAnimationFrame(() => logRef.current?.scrollIntoView?.({ block: 'nearest' }))
  }

  const match = async (session: Session, run: ActivitySummary) => {
    const saved = await coach!.match!(session, run)
    setMatched({ session, ran: saved.date, version: saved.version })
  }
  const undoMatch = async () => {
    if (!matched) return
    setUndoError(null)
    try {
      await coach!.undoMatch!(matched.ran, matched.session.type, matched.version)
      setMatched(null)
      headingRef.current?.focus({ preventScroll: true })
    } catch (e) {
      setUndoError(e instanceof ApiError && e.code === 'check_in_changed' ? CHANGED_SINCE : e instanceof Error ? e.message : 'That didn’t work. Try again.')
    }
  }

  return (
    <section id={panelId} ref={panelRef} className={`day-summary${dedicated ? ' day-detail-page' : ''}${hasRecordedRun ? ' day-has-recording' : ''}`} aria-labelledby={`${id}-title`}>
      {dedicated && <button type="button" className="button button-quiet" onClick={close}>← Back to plan</button>}
      <div className="day-summary-head">
        <h3 id={`${id}-title`} ref={headingRef} tabIndex={-1} aria-label={formatDate(date, 'long')}>{formatDate(date, 'weekday')} · {formatDate(date, 'dayMonth')}</h3>
        <button type="button" className="day-summary-close" aria-label="Close day" onClick={() => close()}>×</button>
      </div>
      {dedicated && primaryRun && onOpenRun && <div className="day-run-analysis-first">
        <p className="wait-tip-label">Your recorded run</p>
        <p className="mono">{formatDistance(primaryRun.distanceKm, units)} · {formatDuration(primaryRun.movingSeconds)}{primaryRun.distanceKm > 0 && primaryRun.movingSeconds > 0 ? ` · ${formatPace(primaryRun.movingSeconds / primaryRun.distanceKm, units)}` : ''}</p>
        <button type="button" className="button button-primary" onClick={() => openRun(primaryRun.id)}>View run analysis →</button>
      </div>}
      <div className="day-summary-columns">
        <section aria-labelledby={`${id}-planned`} className="day-summary-section">
          <h4 id={`${id}-planned`}>Planned</h4>
          {matched && <div className="day-matched"><p ref={matchedRef} tabIndex={-1} role="status">{matched.session.title} is now on {formatDate(matched.ran, 'weekday')} {formatDate(matched.ran, 'dayMonth')}, ticked with your run.</p>
            <button type="button" className="link-button" onClick={() => void undoMatch()}>Undo</button>
            {undoError && <p className="field-error" role="alert">{undoError}</p>}</div>}
          {runSessions.length === 0 && <div className="day-summary-card"><h5>{inPlan ? (strengthSessions.length ? 'No run scheduled' : 'Rest day') : hasRecordedRun ? 'Outside plan' : 'Nothing planned'}</h5><p>{inPlan ? (strengthSessions.length ? 'Strength is tracked separately from running.' : 'No workout scheduled.') : hasRecordedRun ? 'This run was outside your plan’s dates. It stays in your running history.' : 'No training is scheduled for this day.'}</p></div>}
          {runSessions.map(session => {
            const entry = coach?.get(session)
            const complete = done.has(sessionKey(session))
            const viaStrava = completedViaStrava(session, coach)
            const pace = session.targetPace ?? plan.paces.find(pace => pace.zone === session.zone)
            const doneLine = historyReady && (complete || viaStrava || (!!entry && entry.status !== 'Skipped'))
            const finished = historyReady && (complete || viaStrava || hasRecordedRun || (!!entry && entry.status !== 'Skipped'))
            const card = <article key={sessionKey(session)} className="day-summary-card" aria-label={`Planned: ${session.title}`}>
              {<>
                {doneLine && <p className="day-done" role="status">
                  <Runner pose="victory" size={34} className="day-done-runner" />
                  <span><strong>{entry?.status === 'CutShort' ? 'Done, cut short' : 'Done'}</strong>{viaStrava ? ' · from Strava' : ''}</span>
                </p>}
                <h5>{session.title}</h5>
                <RunTypeTag session={session} />
                {/* The status says it once: a finished run already has its Done line above. */}
                {(!doneLine || viaStrava) && <p className="day-summary-status">{!historyReady ? 'Completion history unavailable' : entry?.status === 'Skipped' ? 'Skipped' : viaStrava ? 'Activity recorded via Strava · provisional' : future ? 'Upcoming' : date === today ? 'Scheduled today' : 'No completion recorded'}</p>}
                {finished
                  // A finished run leads with what was recorded; the plan stays one tap away, never a second wall of text.
                  ? <details className="session-more" key={`${sessionKey(session)}:finished`}><summary>Review planned workout</summary><WorkoutCard session={session} units={units} pace={pace} showTitle={false} /></details>
                  : <WorkoutCard key={`${sessionKey(session)}:pending`} session={session} units={units} pace={pace} showTitle={false}>
                    {savedPlanId && (future || date === today) && (session.steps?.length ?? 0) > 0 && !entry && <WorkoutDownload planId={savedPlanId} session={session} />}
                  </WorkoutCard>}
                {historyReady && coach && <StravaCompletion session={session} coach={coach} withRating={!future && session.type !== 'Race'} />}
                {onMove && movable && historyReady && !entry && !complete && session.type !== 'Race' && <button type="button" className="link-button day-move" onClick={() => onMove(session.date)}>Move this run</button>}
                {historyReady && coach?.match && !hasRecordedRun && !entry && !complete && otherRuns(session).length > 0
                  && <RanAnotherDay runs={otherRuns(session)} units={units} onChoose={run => match(session, run)} />}
                {onPlanBreak && (future || date === today) && historyReady && !entry && !complete && session.type !== 'Race' && <button type="button" className="link-button day-move" onClick={() => onPlanBreak(session.date)}>Plan a break</button>}
                {/* Offer a two-tap rating for a recorded or confirmed run. An unlogged past workout stays quiet
                    until the runner deliberately chooses to log it. The saved feedback appears only here. */}
                {historyReady && coach && !future && session.type !== 'Race' && fullForm !== sessionKey(session)
                  && !dismissedRatings.has(sessionKey(session)) && !ratingWasDismissed(plan, session)
                  && ((complete || viaStrava || !!entry || (singlePlannedRun && hasRecordedRun) || expandedRatings.has(sessionKey(session)))
                    ? <PostRunRating session={session} coach={coach} quickTick
                      onFullForm={() => setFullForm(sessionKey(session))}
                      onDismiss={() => {
                        dismissRating(plan, session)
                        dismissPrompt(promptKey({ kind: 'ran', session }))
                        setDismissedRatings(current => new Set(current).add(sessionKey(session)))
                      }}
                      onSaved={ran => onDoneChange(current => withSessionDone(current, session, ran))} />
                    : <button type="button" className="link-button" onClick={() => setExpandedRatings(current => new Set(current).add(sessionKey(session)))}>
                        Log how this run went
                      </button>)}
                {historyReady && coach && fullForm === sessionKey(session) && <CheckInCard session={session} coach={coach} runs={dayRuns} initialOpen onClose={() => setFullForm(null)} onDone={value => onDoneChange(current => withSessionDone(current, session, value))} />}
                {historyReady && !coach && session.type !== 'Race' && !future && <label className="session-done"><input type="checkbox" checked={complete} onChange={event => onDoneChange(current => withSessionDone(current, session, event.target.checked))} /> Complete on this device</label>}
              </>}
            </article>
            return card
          })}
        </section>

        {strengthSessions.length > 0 && <section aria-labelledby={`${id}-strength`} className="day-summary-section day-summary-strength">
          <h4 id={`${id}-strength`}>Strength</h4>
          <p className="day-summary-status">{strengthSessions.map(session => session.gym ? `${session.title} · ${session.gym} body${session.gymDone ? ' · Completed' : ''}` : session.title).join(', ')}{!plan.isPrivate && <> · {count(strengthSessions.reduce((sum, session) => sum + session.exercises.length, 0), 'exercise')}</>}</p>
          {completedStrength.length > 0 && <p className="day-summary-status">{plan.isPrivate ? 'Gym completion saved to your account.' : 'Strength completed on this device.'}</p>}
          <p className="field-help">Exercises and sets are kept in the Strength tab, separate from your run and run analysis.</p>
          {onOpenStrength && <button type="button" className="button button-quiet" onClick={onOpenStrength}>Open strength workouts</button>}
        </section>}
        <section aria-labelledby={`${id}-recorded`} className="day-summary-section">
          <h4 id={`${id}-recorded`}>Recorded</h4>
          {!historyReady && <p role="status">Saved run history is not available yet. Close this day to check loading or retry above the plan.</p>}
          {importsUnavailable && <p role="status">Imported runs have not loaded. Your saved run entries are still available. Refresh Taperday to try loading imports again.</p>}
          {future ? <p className="field-help">This date hasn’t arrived yet. Completed sessions will appear here when recorded.</p> : <>
            {historyReady && coach && entries.filter(entry =>
              entry.isAdditional || entry.activityId || entry.distanceKm != null || !!entry.duration || !!entry.note
              || !sessions.some(session => session.type === entry.sessionType)
            ).map(entry => <div key={entry.id ?? `${entry.date}|${entry.sessionType}`} className="day-summary-saved">
              {entry.isAdditional ? <AdditionalRun entry={entry} coach={coach} runs={dayRuns} onOpenRun={onOpenRun ? openRun : undefined} /> : <>
                {sessions.some(session => session.type === entry.sessionType)
                  ? <RunResult entry={entry} runs={dayRuns} units={units} />
                  : <CheckInCard key={entry.updatedAt} session={savedSession(entry)} coach={{ ...coach, get: () => entry }} runs={dayRuns} done onDone={value => onDoneChange(current => withSessionDone(current, savedSession(entry), value))} />}
                {entry.activityId && dayRuns.find(run => run.id === entry.activityId) && <p className="field-help">{compareWorkoutDistance(savedSession(entry).distanceKm, dayRuns.find(run => run.id === entry.activityId)!.distanceKm).label}</p>}
                {onOpenRun && entry.activityId && dayRuns.some(run => run.id === entry.activityId) && <button type="button" className="link-button" onClick={() => openRun(entry.activityId!)}>View run analysis</button>}
              </>}
              {entry.note && <p className="field-help">Your note: {entry.note}</p>}
            </div>)}
            {unlinked.map(run => <article key={run.id} className="day-summary-card" aria-label={`Recorded run: ${formatDistance(run.distanceKm, units)}`}>
              <p className="wait-tip-label">{run.source.kind === 'Strava' ? 'Strava' : 'Uploaded activity'}</p>
              <h5>{formatDistance(run.distanceKm, units)}</h5>
              <p className="mono">{formatDuration(run.movingSeconds)}{run.distanceKm > 0 && run.movingSeconds > 0 ? ` · ${formatPace(run.movingSeconds / run.distanceKm, units)}` : ''}</p>
              <p className="field-help">Moving time{run.averageHeartRate ? ` · ${run.averageHeartRate} bpm average` : ''}</p>
              {singlePlannedRun && <p className="field-help" aria-label="Distance-only comparison, not a confirmed workout match">{compareWorkoutDistance(singlePlannedRun.distanceKm, run.distanceKm).label} · Same-day activity; not automatically matched to the session.</p>}
              <div className="day-summary-actions">
                {onOpenRun && <button type="button" className="link-button" onClick={() => openRun(run.id)}>View run analysis</button>}
                {historyReady && coach?.saveAdditional && inPlan && <button type="button" className="link-button" onClick={() => logRun(run)}>Log this run</button>}
              </div>
              <RunSticker units={units} run={{ date, title: 'Run completed', distanceKm: run.distanceKm, seconds: run.movingSeconds, source: run.source.kind, averageHeartRate: run.averageHeartRate }} />
            </article>)}
            {historyReady && deviceRuns.map(session => <div key={sessionKey(session)} className="day-summary-card"><h5>{session.title} completed</h5><p className="field-help">Completed on this device. Actual distance and time were not recorded.</p></div>)}
            {historyReady && !importsUnavailable && entries.length === 0 && unlinked.length === 0 && deviceRuns.length === 0 && <div className="day-summary-empty"><p>No activity recorded for this date.</p></div>}
          </>}
          {historyReady && coach && inPlan && !future && <div ref={logRef}><RunLog key={requestedRun?.id ?? 'manual'} plan={plan} coach={coach} runs={dayRuns} fixedDate={date} initialRun={requestedRun} onClose={() => { setRequestedRun(undefined); headingRef.current?.focus({ preventScroll: true }) }} showEntries={false} /></div>}
          {!coach && historyReady && <p className="field-help">{runs?.length ? 'Open your own saved plan to log or edit runs.' : 'On a shared plan, completion ticks stay on this device. Sign in and save your own plan to keep a run log.'}</p>}
        </section>
      </div>
    </section>
  )
}
