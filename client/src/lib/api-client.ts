import { toTimeSpan } from './format'
import type {
  PerformanceOutlook,
  PersonalCoach,
  CoachStatus,
  CoachCheck,
  PrivateBenchmarkResult,
  PrivateCoachPilot,
  PrivatePilotApplied,
  PrivatePilotChange,
  PrivatePilotConsent,
  PrivatePilotPreview,
  AcceptPrivacyRequest,
  Activity,
  ActivitySummary,
  BulkImport,
  CalendarLink,
  CoachingProposal,
  GoalOutlook,
  GoalReview,
  NextGoals,
  RemainingWeekProposal,
  RecoveryReadiness,
  Feeling,
  LifeChange,
  MatchRunRequest,
  LifeProposal,
  LevelGuide,
  LevelPreview,
  LevelRequest,
  PlanLevel,
  BreakPreview,
  BreakRequest,
  Readiness,
  SleepQuality,
  Soreness,
  SyncedCompletion,
  CheckIn,
  CheckInRequest,
  GeneratePlanRequest,
  LoggedRun,
  PersonalBest,
  Prediction,
  Race,
  RunAnalysis,
  RunData,
  SaveShoe,
  Shoe,
  UnwornRun,
  ReminderDevice,
  Reminders,
  Runner,
  SavedPlan,
  SavedPlanSummary,
  SaveProfileRequest,
  Setback,
  StravaDisconnected,
  StravaStatus,
  RaceAimPreview,
  PrivateDays,
  PreparedPlan,
  TrainingPlan,
  TurnOnRemindersRequest,
  TestNotificationResult,
} from './types'
import type {
  ChangeRecovery,
  Journey,
  MaintenancePlan,
  PlanChapter,
  RaceResult,
  RecoveryCheckInRequest,
  RecoveryPlan,
  SaveRaceResult,
  StartMaintenance,
  StartRecovery,
  RaceHistory,
  RaceMemory,
  SaveRaceMemory,
} from '../features/journey/types'

/** A private plan as it would be saved, and the key that accepts exactly this one. */
export interface PrivatePreview { importId: string; token: string; expiresAt: string; replacesCurrent: boolean; plan: TrainingPlan; warnings?: string[]; days?: PrivateDays | null }

/** The one place the app talks to the network. Every failure becomes an ApiError with words a runner can act on. */
export class ApiError extends Error {
  readonly status: number
  readonly fieldErrors: Record<string, string[]>
  /** The API's stable error code, e.g. registration_required or plan_limit. */
  readonly code: string | undefined

  constructor(message: string, status: number, fieldErrors: Record<string, string[]> = {}, code?: string) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.fieldErrors = fieldErrors
    this.code = code
  }
}

const BASE_URL = import.meta.env.VITE_API_BASE_URL ?? ''

/** The API's origin, for links that leave the app (calendar subscriptions). In development it sits behind the dev server. */
export const apiOrigin = (): string => BASE_URL || window.location.origin

interface Problem {
  code?: string
  title?: string | null
  detail?: string | null
  errors?: Record<string, string[]>
}

/** A read that hasn't answered in this long won't: the free server wakes within a minute. */
export const READ_TIMEOUT_MS = 60_000
/** Writes are bounded too, but are never automatically replayed after an uncertain result. */
export const WRITE_TIMEOUT_MS = 60_000
export const UPLOAD_TIMEOUT_MS = 180_000

/** Before the one retry of a read that met a sleeping or restarting server. */
export const RETRY_AFTER_MS = import.meta.env.MODE === 'test' ? 0 : 2_000

/**
 * Starts waking the API the moment the page loads, so it's warming up while the runner signs in. Fire and forget: the
 * answer isn't read (no-cors), and a failure changes nothing.
 */
export function wakeApi(): void {
  if (!BASE_URL) return
  fetch(`${BASE_URL}/health/live`, { mode: 'no-cors', cache: 'no-store' }).catch(() => undefined)
}

/**
 * Whether the API is answering (`live`: the server alone, never the database) or ready (`ready`: its database too).
 * Only ever a hint for the waiting screen, so any failure is simply "not yet".
 */
export async function isUp(check: 'live' | 'ready'): Promise<boolean> {
  try {
    const signal = typeof AbortSignal.timeout === 'function' ? AbortSignal.timeout(READ_TIMEOUT_MS) : undefined
    return (await fetch(`${BASE_URL}/health/${check}`, { cache: 'no-store', signal })).ok
  } catch {
    return false
  }
}

const isRead = (init: RequestInit) => !init.method || init.method === 'GET'

function withTimeout(init: RequestInit): { signal: AbortSignal; dispose: () => void } {
  const ms = isRead(init) ? READ_TIMEOUT_MS : init.body instanceof FormData ? UPLOAD_TIMEOUT_MS : WRITE_TIMEOUT_MS
  const controller = new AbortController()
  // Older Safari has neither timeout() nor any(). Explicit linking keeps its requests bounded as well.
  let timer: ReturnType<typeof setTimeout> | undefined
  const timeout = typeof AbortSignal.timeout === 'function' ? AbortSignal.timeout(ms) : undefined
  const forward = (signal: AbortSignal) => controller.abort(signal.reason)
  const sources = [init.signal, timeout].filter((signal): signal is AbortSignal => !!signal)
  const listeners = sources.map(signal => {
    const listener = () => forward(signal)
    if (signal.aborted) listener()
    else signal.addEventListener('abort', listener, { once: true })
    return () => signal.removeEventListener('abort', listener)
  })
  if (!timeout) timer = setTimeout(() => controller.abort(new DOMException('Request deadline reached', 'TimeoutError')), ms)
  return { signal: controller.signal, dispose: () => { clearTimeout(timer); listeners.forEach(remove => remove()) } }
}

async function request<T>(path: string, init: RequestInit = {}, token?: string): Promise<T> {
  try {
    return await attempt<T>(path, init, token)
  } catch (error) {
    // A sleeping or restarting server answers reads with a dropped connection or a 502/503/504: try once more.
    const retryable = error instanceof ApiError && (error.status === 0 || error.status === 502 || error.status === 503 || error.status === 504)
    if (!retryable || !isRead(init) || init.signal?.aborted) throw error
    await new Promise((resolve) => setTimeout(resolve, RETRY_AFTER_MS))
    return attempt<T>(path, init, token)
  }
}

async function attempt<T>(path: string, init: RequestInit, token?: string): Promise<T> {
  const deadline = withTimeout(init)
  try { return await readResponse<T>(path, init, token, deadline.signal) }
  finally { deadline.dispose() }
}

async function readResponse<T>(path: string, init: RequestInit, token: string | undefined, signal: AbortSignal): Promise<T> {
  let response: Response
  try {
    response = await fetch(`${BASE_URL}${path}`, {
      ...init,
      signal,
      ...(token ? { cache: 'no-store' as RequestCache } : {}),
      headers: {
        Accept: 'application/json',
        // A FormData body sets its own multipart Content-Type, boundary included.
        ...(init.body && !(init.body instanceof FormData) ? { 'Content-Type': 'application/json' } : {}),
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
        ...init.headers,
      },
    })
  } catch (error) {
    // Only an explicitly cancelled caller should bypass recovery. Safari also uses
    // AbortError for deadlines and dropped/backgrounded requests.
    if (init.signal?.aborted) throw error
    if (signal?.aborted) throw new ApiError('Taperday took too long to respond. Please try again.', 0, {}, 'request_timeout')
    throw new ApiError("We couldn't reach Taperday. It may still be waking up: try again in a moment, or check your connection.", 0)
  }

  if (response.status === 204) {
    return undefined as T
  }

  if (response.ok) {
    try {
      return (await response.json()) as T
    } catch (error) {
      if (init.signal?.aborted) throw error
      if (signal?.aborted) throw new ApiError('Taperday took too long to respond. Please try again.', 0, {}, 'request_timeout')
      if (error instanceof DOMException && ['AbortError', 'TimeoutError'].includes(error.name)) {
        throw new ApiError("We couldn't reach Taperday. Please try again.", 0)
      }
      throw new ApiError(isRead(init)
        ? 'Taperday sent an unreadable response. Please try again.'
        : 'We couldn’t confirm that change. Check your saved data before trying again.', 0, {}, 'invalid_response')
    }
  }

  if (response.status === 401) {
    throw new ApiError('Your sign-in has expired. Sign in again to carry on.', 401)
  }

  if (response.status === 429) {
    const wait = Number(response.headers.get('Retry-After'))
    throw new ApiError(
      `That's a lot in a short time. Try again in ${Number.isFinite(wait) && wait > 0 ? `${wait} seconds` : 'a minute'}.`,
      429,
    )
  }

  let problem: Problem = {}
  try {
    problem = (await response.json()) as Problem
  } catch {
    // Not a ProblemDetails body; fall through to the generic message.
  }

  if (response.status >= 500) {
    throw new ApiError('Something went wrong on our side. Please try again in a moment.', response.status)
  }

  throw new ApiError(problem.detail ?? problem.title ?? 'That request didn’t work.', response.status, problem.errors ?? {}, problem.code)
}


export const api = {
  /** The headline races shown on the race step. */
  races: (signal?: AbortSignal) => request<Race[]>('/api/v1/races', { signal }),
  /** Upcoming races whose name or place matches the text (two letters or more), best first. */
  searchRaces: (text: string, signal?: AbortSignal) =>
    request<Race[]>(`/api/v1/races/search?q=${encodeURIComponent(text)}`, { signal }),
  /** One race by its slug, for a plan built for a searched-for race. */
  race: (slug: string, signal?: AbortSignal) => request<Race>(`/api/v1/races/${encodeURIComponent(slug)}`, { signal }),

  plan: (body: GeneratePlanRequest, signal?: AbortSignal) =>
    request<TrainingPlan>('/api/v1/plans', { method: 'POST', body: JSON.stringify(body), signal }),

  /** How big an ask a goal is, before a plan is built for it. */
  checkGoal: (body: GeneratePlanRequest, signal?: AbortSignal) =>
    request<GoalOutlook>('/api/v1/plans/goal', { method: 'POST', body: JSON.stringify(body), signal }),

  /** The same plan at each level, in this runner's own distances, and the level that suits them. */
  planLevels: (body: GeneratePlanRequest, signal?: AbortSignal) =>
    request<LevelGuide>('/api/v1/plans/levels', { method: 'POST', body: JSON.stringify(body), signal }),

  predict: (fromKm: number, seconds: number, toKm: number, signal?: AbortSignal) => {
    const query = new URLSearchParams({ fromKm: String(fromKm), time: toTimeSpan(seconds), toKm: String(toKm) })
    return request<Prediction>(`/api/v1/predictions?${query}`, { signal })
  },

  /** Stops Taperday's news and update emails, with the key from an email's unsubscribe link. No sign-in: the key is enough. */
  unsubscribe: (token: string) =>
    request<void>('/api/v1/unsubscribe', { method: 'POST', body: JSON.stringify({ token }) }),

  // Signed-in calls take the access token explicitly, so this module never holds sign-in state.
  me: {
    privateCoachPilot: {
      assistantPackage: (token: string, signal?: AbortSignal) => request<{ resource: string | null; context: PrivateCoachPilot & { garminWeeks?: unknown[] | null } }>('/api/v1/me/private-coach-pilot/assistant-package', { signal, cache: 'no-store' }, token),
      recordingFeedback: (token: string, body: { activityId: string; hardEffort: boolean; effort: number | null }, signal?: AbortSignal) => request<PrivateCoachPilot>('/api/v1/me/private-coach-pilot/recording-feedback', { method: 'POST', body: JSON.stringify(body), signal }, token),
      removeRecordingFeedback: (token: string, activityId: string, signal?: AbortSignal) => request<PrivateCoachPilot>(`/api/v1/me/private-coach-pilot/recording-feedback/${encodeURIComponent(activityId)}`, { method: 'DELETE', signal }, token),
      get: (token: string, signal?: AbortSignal) => request<PrivateCoachPilot>('/api/v1/me/private-coach-pilot', { signal, cache: 'no-store' }, token),
      consent: (token: string, body: PrivatePilotConsent, signal?: AbortSignal) => request<PrivateCoachPilot>('/api/v1/me/private-coach-pilot/consent', { method: 'PUT', body: JSON.stringify(body), signal }, token),
      addBenchmark: (token: string, body: Omit<PrivateBenchmarkResult, 'id'>, signal?: AbortSignal) => request<PrivateCoachPilot>('/api/v1/me/private-coach-pilot/benchmarks', { method: 'POST', body: JSON.stringify(body), signal }, token),
      removeBenchmark: (token: string, id: string, signal?: AbortSignal) => request<PrivateCoachPilot>(`/api/v1/me/private-coach-pilot/benchmarks/${encodeURIComponent(id)}`, { method: 'DELETE', signal }, token),
      preview: (token: string, body: PrivatePilotChange, signal?: AbortSignal) => request<PrivatePilotPreview>('/api/v1/me/private-coach-pilot/preview', { method: 'POST', body: JSON.stringify(body), signal }, token),
      review: (token: string, previewToken: string, signal?: AbortSignal) => request<PrivatePilotPreview>('/api/v1/me/private-coach-pilot/review', { method: 'POST', body: JSON.stringify({ token: previewToken }), signal }, token),
      apply: (token: string, previewToken: string, signal?: AbortSignal) => request<PrivatePilotApplied>('/api/v1/me/private-coach-pilot/apply', { method: 'POST', body: JSON.stringify({ token: previewToken }), signal }, token),
      undo: (token: string, revisionId: string, signal?: AbortSignal) => request<PrivatePilotApplied>('/api/v1/me/private-coach-pilot/undo', { method: 'POST', body: JSON.stringify({ revisionId }), signal }, token),
    },
    preparedPlan: (token: string, signal?: AbortSignal) => request<PreparedPlan | undefined>('/api/v1/me/private-prescriptions/prepared', { signal }, token),
    previewPreparedPlan: (token: string, id: string, days?: PrivateDays) => request<PrivatePreview>(`/api/v1/me/private-prescriptions/prepared/${id}/preview`, { method: 'POST', body: JSON.stringify({ days: days ?? null }) }, token),
    privateAccess: (token: string) => request<{ enabled: boolean }>('/api/v1/me/private-prescriptions/access', {}, token),
    previewPrivateImport: (token: string, payload: unknown) => request<PrivatePreview>('/api/v1/me/private-prescriptions/preview', { method: 'POST', body: JSON.stringify(payload) }, token),
    activatePrivateImport: (token: string, id: string, previewToken: string) => request<{ planId: string; isCurrent: boolean }>(`/api/v1/me/private-prescriptions/${id}/activate`, { method: 'POST', body: JSON.stringify({ token: previewToken, consentToReplace: true }) }, token),
    completePrivateGym: (token: string, planId: string, id: string, done: boolean) => request<TrainingPlan>(`/api/v1/me/private-prescriptions/plans/${planId}/gym/${id}`, { method: 'PUT', body: JSON.stringify({ done }) }, token),
    movePrivateGym: (token: string, planId: string, id: string, target: string | null, previewToken?: string) => request<{ token: string; proposed: TrainingPlan }>(`/api/v1/me/private-prescriptions/plans/${planId}/gym/${id}/move`, { method: 'POST', body: JSON.stringify({ target, token: previewToken }) }, token),

    get: (token: string, signal?: AbortSignal) => request<Runner>('/api/v1/me', { signal }, token),
    save: (token: string, body: SaveProfileRequest) =>
      request<Runner>('/api/v1/me', { method: 'PUT', body: JSON.stringify(body) }, token),
    acceptPrivacy: (token: string, body: AcceptPrivacyRequest) =>
      request<Runner>('/api/v1/me/privacy', { method: 'PUT', body: JSON.stringify(body) }, token),
    exportData: (token: string) => request<unknown>('/api/v1/me/export', {}, token),
    remove: (token: string) => request<void>('/api/v1/me', { method: 'DELETE' }, token),
    /** The secret for the runner's personal calendar feed, made the first time it's asked for. */
    calendar: (token: string) => request<CalendarLink>('/api/v1/me/calendar', {}, token),
    /** A new calendar secret: the old link stops working. */
    resetCalendar: (token: string) => request<CalendarLink>('/api/v1/me/calendar/reset', { method: 'POST' }, token),
    /** The runner's own picture as a data URL, or undefined when they haven't added one (the app shows their initials). */
    photo: (token: string) => request<{ dataUrl: string } | undefined>('/api/v1/me/photo', {}, token),
    /** Adds or replaces the runner's picture: a small JPEG data URL, already shrunk on the device. */
    setPhoto: (token: string, dataUrl: string) =>
      request<{ dataUrl: string }>('/api/v1/me/photo', { method: 'PUT', body: JSON.stringify({ dataUrl }) }, token),
    removePhoto: (token: string) => request<void>('/api/v1/me/photo', { method: 'DELETE' }, token),
    plans: (token: string) => request<SavedPlanSummary[]>('/api/v1/me/plans', {}, token),
    plan: (token: string, id: string) => request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}`, {}, token),
    /** Saves as the runner's current plan. With a plan already, replaceCurrent must be true (the API answers 409 plan_active otherwise). */
    savePlan: (token: string, plan: GeneratePlanRequest, name?: string, replaceCurrent = false, expectedPlanId?: string, signal?: AbortSignal, expectedAnswers?: string | null) =>
      request<SavedPlanSummary>('/api/v1/me/plans', { method: 'POST', body: JSON.stringify({ name: name ?? null, plan, replaceCurrent, expectedPlanId, expectedAnswers: expectedAnswers ?? undefined }), signal }, token),
    /**
     * Opens the saved plan with accepted coaching calls. New suggestions are previewed and applied separately.
     */
    coachPlan: (token: string, id: string) =>
      request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}/coach`, { method: 'POST' }, token),
    reviewCoaching: (token: string, id: string, recovery: RecoveryReadiness = 'NotReported') => request<CoachingProposal>(`/api/v1/me/plans/${encodeURIComponent(id)}/coach/proposal?recovery=${encodeURIComponent(recovery)}&includeUpgrade=true`, {}, token),
    coachingFocus: (token: string, id: string, proposalToken: string, recovery: RecoveryReadiness = 'NotReported') => request<{ tip: string; assisted: boolean }>(`/api/v1/me/plans/${encodeURIComponent(id)}/coach/focus`, { method: 'POST', body: JSON.stringify({ token: proposalToken, recovery, includeUpgrade: true }) }, token),
    /** A faster or slower goal the rules suggest, previewed. Nothing changes until it's applied with its token. */
    reviewGoal: (token: string, id: string) => request<GoalReview>(`/api/v1/me/plans/${encodeURIComponent(id)}/goal/proposal`, {}, token),
    declineGoal: (token: string, id: string, proposalToken: string) => request<GoalReview>(`/api/v1/me/plans/${encodeURIComponent(id)}/goal/decline`, { method: 'POST', body: JSON.stringify({ token: proposalToken }) }, token),
    chosenGoal: (token: string, id: string, chosenAim: string, previewToken?: string) => request<GoalReview>(`/api/v1/me/plans/${encodeURIComponent(id)}/goal/apply`, { method: 'POST', body: JSON.stringify({ chosenAim, token: previewToken }) }, token),
    applyGoal: (token: string, id: string, proposalToken: string) => request<GoalReview>(`/api/v1/me/plans/${encodeURIComponent(id)}/goal/apply`, { method: 'POST', body: JSON.stringify({ token: proposalToken }) }, token),
    /** How hard the plan is now, and whether it can still be changed. Never kept: it reads recent runs. */
    planLevel: (token: string, id: string) => request<PlanLevel>(`/api/v1/me/plans/${encodeURIComponent(id)}/level`, { cache: 'no-store' }, token),
    /** The plan made easier or harder, previewed. Nothing changes until it's applied with its token. */
    previewLevel: (token: string, id: string, change: LevelRequest) => request<LevelPreview>(`/api/v1/me/plans/${encodeURIComponent(id)}/level/preview`, { method: 'POST', body: JSON.stringify(change) }, token),
    applyLevel: (token: string, id: string, change: LevelRequest, previewToken: string) => request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}/level/apply`, { method: 'POST', body: JSON.stringify({ ...change, token: previewToken }) }, token),
    applyCoaching: (token: string, id: string, proposalToken: string, recovery: RecoveryReadiness = 'NotReported') => request<CoachingProposal>(`/api/v1/me/plans/${encodeURIComponent(id)}/coach/apply`, { method: 'POST', body: JSON.stringify({ token: proposalToken, recovery, includeUpgrade: true }) }, token),
    /** Declines the reviewed suggestion: nothing changes, and the answer goes into the coaching history. */
    declineCoaching: (token: string, id: string, proposalToken: string, recovery: RecoveryReadiness = 'NotReported') => request<CoachingProposal>(`/api/v1/me/plans/${encodeURIComponent(id)}/coach/decline`, { method: 'POST', body: JSON.stringify({ token: proposalToken, recovery, includeUpgrade: true }) }, token),
    /** Where the runner stands now, from the runs held today. Never kept: a synced run lapses after 7 days. */
    outlook: (token: string, id: string) => request<PerformanceOutlook>(`/api/v1/me/plans/${encodeURIComponent(id)}/outlook`, { cache: 'no-store' }, token),
    previewRaceAim: (token: string, id: string, aim: string, trainFrom: string) =>
      request<RaceAimPreview>(`/api/v1/me/plans/${encodeURIComponent(id)}/race-aim/preview`, { method: 'POST', body: JSON.stringify({ aim, trainFrom }) }, token),
    setRaceAim: (token: string, id: string, aim: string | null, trainFrom?: string, stamp?: string) =>
      request<{ aim: string | null }>(`/api/v1/me/plans/${encodeURIComponent(id)}/race-aim`, { method: 'PUT', body: JSON.stringify({ aim, trainFrom, stamp }) }, token),
    /** Planned sessions a held Strava run completes, worked out on each read and never stored. */
    stravaCompletions: (token: string, id: string) => request<SyncedCompletion[]>(`/api/v1/me/plans/${encodeURIComponent(id)}/strava-completions`, { cache: 'no-store' }, token),
    /** The runner's daily readiness check-ins, newest first (today and up to 13 days before). */
    readiness: (token: string) => request<Readiness[]>('/api/v1/me/readiness', { cache: 'no-store' }, token),
    /** Logs or changes how the runner felt on a day. */
    logReadiness: (token: string, date: string, body: { feeling: Feeling; sleep?: SleepQuality | null; soreness?: Soreness | null; note?: string | null }) => request<Readiness>(`/api/v1/me/readiness/${encodeURIComponent(date)}`, { method: 'PUT', body: JSON.stringify(body) }, token),
    /** Clears a day's check-in. */
    clearReadiness: (token: string, date: string) => request<void>(`/api/v1/me/readiness/${encodeURIComponent(date)}`, { method: 'DELETE' }, token),
    /** With `reported`, only what the runner reported counts: days without a check-in aren't treated as missed. */
    reviewRemainingWeek: (token: string, id: string, reported = false) => request<RemainingWeekProposal>(`/api/v1/me/plans/${encodeURIComponent(id)}/remaining-week/proposal${reported ? '?reported=true' : ''}`, { cache: 'no-store' }, token),
    applyRemainingWeek: (token: string, id: string, proposalToken: string, reported = false) => request<RemainingWeekProposal>(`/api/v1/me/plans/${encodeURIComponent(id)}/remaining-week/apply`, { method: 'POST', body: JSON.stringify({ token: proposalToken, reported }) }, token),
    /** Previews what a situation (missed run, short day, travel, illness, moving the long run) would change. */
    previewLifeChange: (token: string, id: string, change: LifeChange) => request<LifeProposal>(`/api/v1/me/plans/${encodeURIComponent(id)}/life-happens/preview`, { method: 'POST', body: JSON.stringify(change) }, token),
    /** Applies exactly the previewed change. */
    applyLifeChange: (token: string, id: string, change: LifeChange, proposalToken: string) => request<LifeProposal>(`/api/v1/me/plans/${encodeURIComponent(id)}/life-happens/apply`, { method: 'POST', body: JSON.stringify({ change, token: proposalToken }) }, token),
    /** What a planned break would do to the plan. Nothing is saved. */
    previewBreak: (token: string, id: string, rest: BreakRequest) => request<BreakPreview>(`/api/v1/me/plans/${encodeURIComponent(id)}/breaks/preview`, { method: 'POST', body: JSON.stringify(rest) }, token),
    /** Saves exactly the previewed break. With the break's id, it changes that one. */
    saveBreak: (token: string, id: string, rest: BreakRequest, previewToken: string) => request<BreakPreview>(`/api/v1/me/plans/${encodeURIComponent(id)}/breaks`, { method: 'POST', body: JSON.stringify({ break: rest, token: previewToken }) }, token),
    /** Takes back a break that hasn't started. */
    cancelBreak: (token: string, id: string, breakId: string) => request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}/breaks/${encodeURIComponent(breakId)}`, { method: 'DELETE' }, token),
    /** The runner is ready to train again. */
    welcomeBack: (token: string, id: string, breakId: string) => request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}/breaks/${encodeURIComponent(breakId)}/welcome-back`, { method: 'POST' }, token),
    /** Puts upcoming days back as the plan first wrote them. */
    restoreSessions: (token: string, id: string, dates: string[]) => request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}/adjustments/restore`, { method: 'POST', body: JSON.stringify({ dates }) }, token),
    /** The runner's check-ins on one saved plan: how each run went. */
    checkIns: (token: string, planId: string) => request<CheckIn[]>(`/api/v1/me/plans/${encodeURIComponent(planId)}/check-ins`, {}, token),
    /** Saves (or replaces) the check-in for the run planned on that day. */
    saveCheckIn: (token: string, planId: string, date: string, sessionType: string, body: CheckInRequest) =>
      request<CheckIn>(
        `/api/v1/me/plans/${encodeURIComponent(planId)}/check-ins/${encodeURIComponent(date)}/${encodeURIComponent(sessionType)}`,
        { method: 'PUT', body: JSON.stringify(body) },
        token,
      ),
    /** Says a recording from another day was the run planned on `date`. Returns the tick, on the day it was run. */
    matchRun: (token: string, planId: string, body: MatchRunRequest) =>
      request<CheckIn>(`/api/v1/me/plans/${encodeURIComponent(planId)}/check-ins/matches`, { method: 'POST', body: JSON.stringify(body) }, token),
    saveAdditionalRun: (token: string, planId: string, id: string, date: string, sessionType: string, body: CheckInRequest) =>
      request<CheckIn>(`/api/v1/me/plans/${encodeURIComponent(planId)}/check-ins/additional/${encodeURIComponent(id)}/${encodeURIComponent(date)}/${encodeURIComponent(sessionType)}`,
        { method: 'PUT', body: JSON.stringify(body) }, token),
    deleteAdditionalRun: (token: string, planId: string, id: string, expectedVersion?: string | null) =>
      request<void>(`/api/v1/me/plans/${encodeURIComponent(planId)}/check-ins/additional/${encodeURIComponent(id)}${expectedVersion ? `?expectedVersion=${encodeURIComponent(expectedVersion)}` : ''}`, { method: 'DELETE' }, token),
    deleteCheckIn: (token: string, planId: string, date: string, sessionType: string, expectedVersion?: string | null) =>
      request<void>(
        `/api/v1/me/plans/${encodeURIComponent(planId)}/check-ins/${encodeURIComponent(date)}/${encodeURIComponent(sessionType)}${expectedVersion ? `?expectedVersion=${encodeURIComponent(expectedVersion)}` : ''}`,
        { method: 'DELETE' },
        token,
      ),
    /** "Replan from here" for a saved plan: rebuilt from replanFrom after a setback. A second replan replaces the first. */
    replanPlan: (token: string, id: string, replan: { replanFrom: string; setback: Setback; recentWeeklyKm: number | null }) =>
      request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}/replan`, { method: 'POST', body: JSON.stringify(replan) }, token),
    /** Undoes the replan: the saved plan is back as first built. */
    undoReplan: (token: string, id: string) =>
      request<SavedPlan>(`/api/v1/me/plans/${encodeURIComponent(id)}/replan`, { method: 'DELETE' }, token),
    /** Makes a past plan current again; the current one becomes a past plan. */
    restorePlan: (token: string, id: string) =>
      request<SavedPlanSummary>(`/api/v1/me/plans/${encodeURIComponent(id)}/restore`, { method: 'POST' }, token),
    deletePlan: (token: string, id: string) =>
      request<void>(`/api/v1/me/plans/${encodeURIComponent(id)}`, { method: 'DELETE' }, token),
    activities: (token: string) => request<ActivitySummary[]>('/api/v1/me/activities', {}, token),
    activity: (token: string, id: string) => request<Activity>(`/api/v1/me/activities/${encodeURIComponent(id)}`, {}, token),
    runAnalysis: (token: string, id: string, signal?: AbortSignal) =>
      request<RunAnalysis>(`/api/v1/me/activities/${encodeURIComponent(id)}/analysis`, { signal }, token),
    // Several .fit files in one request: the browser has already unzipped them, the server reads them.
    uploadActivities: (token: string, files: readonly File[], signal?: AbortSignal) => {
      const body = new FormData()
      for (const file of files) body.append('files', file, file.name)
      return request<BulkImport>('/api/v1/me/activities/batch', { method: 'POST', body, signal }, token)
    },
    deleteActivity: (token: string, id: string) =>
      request<void>(`/api/v1/me/activities/${encodeURIComponent(id)}`, { method: 'DELETE' }, token),
    bests: (token: string) => request<PersonalBest[]>('/api/v1/me/activities/bests', {}, token),
    /** Where the runner's runs came from, what makes up this week's and month's totals, duplicates, gaps and sync problems. */
    runData: (token: string) => request<RunData>('/api/v1/me/run-data', { cache: 'no-store' }, token),
    shoes: (token: string) => request<Shoe[]>('/api/v1/me/shoes', { cache: 'no-store' }, token),
    createShoe: (token: string, shoe: SaveShoe) => request<Shoe>('/api/v1/me/shoes', { method: 'POST', body: JSON.stringify(shoe) }, token),
    updateShoe: (token: string, id: string, shoe: SaveShoe) =>
      request<Shoe>(`/api/v1/me/shoes/${encodeURIComponent(id)}`, { method: 'PUT', body: JSON.stringify(shoe) }, token),
    deleteShoe: (token: string, id: string) => request<void>(`/api/v1/me/shoes/${encodeURIComponent(id)}`, { method: 'DELETE' }, token),
    /** Puts one run (or a check-in with a distance) on a pair; no pair takes it off. */
    wearShoe: (token: string, shoeId: string | null, run: { activityId?: string; checkInId?: string }) =>
      request<void>('/api/v1/me/shoes/worn', { method: 'PUT', body: JSON.stringify({ shoeId, ...run }) }, token),
    addRunsToShoe: (token: string, id: string, activityIds: readonly string[], checkInIds: readonly string[]) =>
      request<{ added: number }>(`/api/v1/me/shoes/${encodeURIComponent(id)}/runs`, { method: 'POST', body: JSON.stringify({ activityIds, checkInIds }) }, token),
    unwornRuns: (token: string) => request<UnwornRun[]>('/api/v1/me/shoes/unworn-runs', { cache: 'no-store' }, token),
    retryStrava: (token: string) => request<{ retried: number }>('/api/v1/me/run-data/retry-strava', { method: 'POST' }, token),
    deleteActivities: (token: string, activityIds: readonly string[]) =>
      request<{ deleted: number }>('/api/v1/me/run-data/delete', { method: 'POST', body: JSON.stringify({ activityIds }) }, token),
    /** The personal coach's latest weekly review and its changes. 404 for every runner it isn't switched on for. */
    personalCoach: (token: string) => request<PersonalCoach>('/api/v1/me/personal-coach', { cache: 'no-store' }, token),
    /** Accept or decline the coach's suggestion for the week after the one reviewed; returns the coach as it now stands. */
    answerCoachSuggestion: (token: string, weekStart: string, accept: boolean) =>
      request<PersonalCoach>(`/api/v1/me/personal-coach/suggestions/${encodeURIComponent(weekStart)}/${accept ? 'accept' : 'decline'}`, { method: 'POST' }, token),
    /** Undo an accepted weekly recommendation: every session it changed goes back together. */
    /** Owner-only coach status; 404 for everyone else. */
    coachStatus: (token: string) => request<CoachStatus>('/api/v1/me/personal-coach/status', { cache: 'no-store' }, token),
    /** Owner-only live checks: one synthetic AI request, or a read of the last week from Garmin. Nothing is stored. */
    checkCoach: (token: string, which: 'ai' | 'garmin') =>
      request<CoachCheck>(`/api/v1/me/personal-coach/status/check-${which}`, { method: 'POST' }, token),
    undoCoachChange: (token: string, weekStart: string) =>
      request<PersonalCoach>(`/api/v1/me/personal-coach/changes/${encodeURIComponent(weekStart)}/undo`, { method: 'POST' }, token),
    /** One planned run of the runner's own saved plan as a .FIT workout, built on the server from the saved plan. */
    workoutFile: async (token: string, planId: string, date: string, type: string): Promise<Blob> => {
      const response = await fetch(`${BASE_URL}/api/v1/me/plans/${encodeURIComponent(planId)}/sessions/${encodeURIComponent(date)}/${encodeURIComponent(type)}/workout.fit`, { headers: { Authorization: `Bearer ${token}` }, cache: 'no-store' })
      if (!response.ok) {
        const problem = await response.json().catch(() => null) as { errors?: Record<string, string[]> } | null
        throw new ApiError(response.status === 401 ? 'Your sign-in has expired. Sign in again to carry on.' : problem?.errors?.session?.[0] ?? 'The download didn’t work. Try again in a moment.', response.status)
      }
      return response.blob()
    },
    /** Every run as a CSV file (not JSON, so it skips the JSON request helper). */
    exportRuns: async (token: string): Promise<Blob> => {
      const response = await fetch(`${BASE_URL}/api/v1/me/run-data/export.csv`, { headers: { Authorization: `Bearer ${token}` }, cache: 'no-store' })
      if (!response.ok) throw new ApiError(response.status === 401 ? 'Your sign-in has expired. Sign in again to carry on.' : 'The download didn’t work. Try again in a moment.', response.status)
      return response.blob()
    },
    /** The runs behind the long-term totals: sessions ticked off (at the plan's distance) and uploads, plus Strava's current copies when asked. */
    running: (token: string, includeSynced = false) => request<LoggedRun[]>(`/api/v1/me/running${includeSynced ? '?includeSynced=true' : ''}`, { cache: 'no-store' }, token),
    /** Every kept run since the runner started (uploads and ticks), for the all-time totals. */
    allTimeRunning: (token: string) => request<LoggedRun[]>('/api/v1/me/running?allTime=true', { cache: 'no-store' }, token),
    sendFeedback: (token: string, message: string, page: string) =>
      request<void>('/api/v1/me/feedback', { method: 'POST', body: JSON.stringify({ message, page }) }, token),
    /** The running journey: past and current plans, achievements, race results, recovery and maintenance. */
    journey: {
      get: (token: string, page = 0) => request<Journey>(`/api/v1/me/journey${page ? `?page=${page}` : ''}`, { cache: 'no-store' }, token),
      nextGoals: (token: string) => request<NextGoals>('/api/v1/me/journey/next-goals', { cache: 'no-store' }, token),
      races: (token: string) => request<RaceHistory>('/api/v1/me/journey/races', { cache: 'no-store' }, token),
      saveRace: (token: string, id: string, body: SaveRaceMemory) =>
        request<RaceMemory>(`/api/v1/me/journey/races/${encodeURIComponent(id)}`, { method: 'PUT', body: JSON.stringify(body) }, token),
      deleteRace: (token: string, id: string, expectedVersion: string) =>
        request<void>(`/api/v1/me/journey/races/${encodeURIComponent(id)}?expectedVersion=${encodeURIComponent(expectedVersion)}`, { method: 'DELETE' }, token),
      archive: (token: string, id: string, expectedVersion: string) =>
        request<void>(`/api/v1/me/journey/plans/${encodeURIComponent(id)}/archive`, { method: 'POST', body: JSON.stringify({ expectedVersion }) }, token),
      chapter: (token: string, planId: string) =>
        request<PlanChapter>(`/api/v1/me/journey/plans/${encodeURIComponent(planId)}`, { cache: 'no-store' }, token),
      celebrated: (token: string, achievementId: string) =>
        request<void>(`/api/v1/me/journey/achievements/${encodeURIComponent(achievementId)}/celebrated`, { method: 'POST' }, token),
      saveRaceResult: (token: string, planId: string, body: SaveRaceResult) =>
        request<RaceResult>(`/api/v1/me/journey/plans/${encodeURIComponent(planId)}/race-result`, { method: 'PUT', body: JSON.stringify(body) }, token),
      deleteRaceResult: (token: string, planId: string) =>
        request<void>(`/api/v1/me/journey/plans/${encodeURIComponent(planId)}/race-result`, { method: 'DELETE' }, token),
      startRecovery: (token: string, body: StartRecovery) =>
        request<RecoveryPlan>('/api/v1/me/journey/recovery', { method: 'POST', body: JSON.stringify(body) }, token),
      changeRecovery: (token: string, id: string, body: ChangeRecovery) =>
        request<RecoveryPlan>(`/api/v1/me/journey/recovery/${encodeURIComponent(id)}`, { method: 'PATCH', body: JSON.stringify(body) }, token),
      checkIn: (token: string, id: string, body: RecoveryCheckInRequest) =>
        request<RecoveryPlan>(`/api/v1/me/journey/recovery/${encodeURIComponent(id)}/check-ins`, { method: 'POST', body: JSON.stringify(body) }, token),
      startMaintenance: (token: string, body: StartMaintenance) =>
        request<MaintenancePlan>('/api/v1/me/journey/maintenance', { method: 'POST', body: JSON.stringify(body) }, token),
      endMaintenance: (token: string) => request<void>('/api/v1/me/journey/maintenance', { method: 'DELETE' }, token),
    },
    reminders: {
      get: (token: string) => request<Reminders>('/api/v1/me/reminders', {}, token),
      turnOn: (token: string, body: TurnOnRemindersRequest) =>
        request<ReminderDevice>('/api/v1/me/reminders/devices', { method: 'PUT', body: JSON.stringify(body) }, token),
      turnOff: (token: string, id: string) =>
        request<void>(`/api/v1/me/reminders/devices/${encodeURIComponent(id)}`, { method: 'DELETE' }, token),
      test: (token: string, id: string, deviceKey: string) =>
        request<TestNotificationResult>(`/api/v1/me/reminders/devices/${encodeURIComponent(id)}/test`,
          { method: 'POST', body: JSON.stringify({ deviceKey }) }, token),
    },
    strava: {
      status: (token: string) => request<StravaStatus>('/api/v1/me/sync/strava', {}, token),
      /** Where to send the runner to approve Taperday on Strava. */
      authorize: (token: string) => request<{ authorizeUrl: string }>('/api/v1/me/sync/strava/authorize', { method: 'POST' }, token),
      connect: (token: string, body: { code: string; state: string; scope: string | null }) =>
        request<StravaStatus>('/api/v1/me/sync/strava', { method: 'POST', body: JSON.stringify(body) }, token),
      catchUp: (token: string) => request<StravaStatus>('/api/v1/me/sync/strava/catch-up', { method: 'POST' }, token),
      disconnect: (token: string) => request<StravaDisconnected>('/api/v1/me/sync/strava', { method: 'DELETE' }, token),
    },
  },
}
