import { WEEK, type BreakActivity, type PlannedHoliday, type DayOfWeek, type Experience, type GeneratePlanRequest, type RunWalkMode, type Setback, type TrainingLevel } from './types'
import { parseTimeSpan, toTimeSpan } from './format'

/** Everything needed to rebuild a plan. It lives in the URL, so a plan is shared by sharing the link. */
export interface PlanInputs {
  raceSlug?: string
  raceName?: string
  distanceKm?: number
  raceDate?: string
  /** Resolved metadata retained by a saved plan. Live catalogue details still take precedence on the API. */
  raceSnapshot?: { name?: string; date: string; distanceKm: number }
  goalSeconds: number
  runDays: DayOfWeek[]
  longRunDay: DayOfWeek
  currentWeeklyKm?: number
  experience: Experience
  strengthDays: DayOfWeek[]
  planFrom?: string
  /** The day the runner chose to start, as YYYY-MM-DD. Undefined: the next Monday, as every plan before. */
  startOn?: string
  /**
   * The plan generator version the plan was first built with. Undefined is version 1: every link made before plans were
   * shaped per distance, which keeps its shape. New plans get LATEST_PLAN_VERSION.
   */
  version?: number
  /**
   * Run/walk on the long runs and race day, when the runner chose: always ('On') or never ('Off'). Undefined is
   * automatic, decided from the goal, so it never shows in a link.
   */
  runWalk?: Exclude<RunWalkMode, 'Auto'>
  /** How hard the plan is, from version 5 on. */
  level?: TrainingLevel
  /** A different level for the workouts only. Undefined: the same as the plan. */
  workouts?: TrainingLevel
  /** Where a plan made easier or harder part-way changes over. The server sets it; the client only carries it. */
  levelFrom?: LevelFromInputs
  /** "Replan from here": the plan is rebuilt from this day, after this setback. Both or neither. */
  replan?: ReplanInputs
  /** Known time away, entered with a new plan. A saved plan keeps its own breaks instead. */
  holidays?: PlannedHoliday[]
  /** A recent race or hard effort. It never changes the plan: it lets the coach say whether the goal is realistic. */
  recent?: RecentResultInputs
}

export interface RecentResultInputs {
  km: number
  seconds: number
  /** The day it was run, as YYYY-MM-DD. */
  date: string
}

export interface LevelFromInputs {
  /** The Monday the new level starts on, as YYYY-MM-DD. */
  date: string
  /** The planned distance and long run of the week before it. */
  km: number
  longKm: number
}

export interface ReplanInputs {
  from: string
  setback: Setback
  /** What the runner ran last week. Needed when they're behind; optional otherwise. */
  recentWeeklyKm?: number
  /** The goal they had that day. The slower goal a rebuild suggests is worked out from it, so agreeing never slows it twice. */
  goalSeconds?: number
}

/** The generator version a new plan is built with. Older links and saved plans keep theirs. */
export const LATEST_PLAN_VERSION = 5

/** The first generator version with run/walk. Older plans keep the sessions they had. */
export const RUN_WALK_VERSION = 3

/** The first generator version with Easy, Medium and Hard. Older plans have no level. */
export const LEVELS_VERSION = 5

/** What a plan with levels is when nobody has said. */
export const DEFAULT_LEVEL: TrainingLevel = 'Medium'

// Short and readable in a shared link: ?re=2026-12-03&why=ill&last=18
const SETBACK_CODES: Record<Setback, string> = {
  MissedTraining: 'missed',
  Illness: 'ill',
  Injury: 'injured',
  Behind: 'behind',
}

const DAY_CODES: Record<DayOfWeek, string> = {
  Monday: 'mo',
  Tuesday: 'tu',
  Wednesday: 'we',
  Thursday: 'th',
  Friday: 'fr',
  Saturday: 'sa',
  Sunday: 'su',
}

// ?rw=on or ?rw=off. Automatic is the default and leaves it out.
const RUN_WALK_CODES: Record<Exclude<RunWalkMode, 'Auto'>, string> = { On: 'on', Off: 'off' }

// ?lvl=hard&work=medium&lvlfrom=2026-11-16,42.5,16
const LEVEL_CODES: Record<TrainingLevel, string> = { Easy: 'easy', Medium: 'medium', Hard: 'hard' }

const levelFromCode = (code: string | null) => (Object.keys(LEVEL_CODES) as TrainingLevel[]).find((l) => LEVEL_CODES[l] === code)

const hasLevels = (version: number | undefined) => (version ?? 1) >= LEVELS_VERSION

/**
 * A plan's level, written one way so the same plan always reads the same: always there from version 5 (Medium unless the
 * runner chose), never before it, and the workouts only when they differ.
 */
function levelInputs(version: number | undefined, level: TrainingLevel | null | undefined, workouts: TrainingLevel | null | undefined, from: LevelFromInputs | undefined): Pick<PlanInputs, 'level' | 'workouts' | 'levelFrom'> {
  if (!hasLevels(version)) return {}
  const chosen = level ?? DEFAULT_LEVEL
  return { level: chosen, ...(workouts && workouts !== chosen ? { workouts } : {}), ...(from ? { levelFrom: from } : {}) }
}

/** The runner's own run/walk choice, or undefined for automatic. Anything else is dropped, not guessed at. */
const explicitRunWalk = (value: RunWalkMode | string | null | undefined): PlanInputs['runWalk'] =>
  value === 'On' || value === 'Off' ? value : undefined

const EXPERIENCE: readonly Experience[] = ['New', 'Regular', 'Experienced']
const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/

const encodeDays = (days: DayOfWeek[]) => WEEK.filter((d) => days.includes(d)).map((d) => DAY_CODES[d]).join('.')

const decodeDays = (value: string | null): DayOfWeek[] =>
  value ? WEEK.filter((d) => value.split('.').includes(DAY_CODES[d])) : []

const positive = (value: string | null): number | undefined => {
  if (value === null || value.trim() === '') return undefined
  const n = Number(value)
  return Number.isFinite(n) && n > 0 ? n : undefined
}

// All three or nothing, on a Monday: part of a changeover is dropped, not guessed at.
function levelFrom(date: string | null | undefined, km: number | undefined, longKm: number | undefined): LevelFromInputs | undefined {
  if (!date || !ISO_DATE.test(date) || new Date(`${date}T00:00:00Z`).getUTCDay() !== 1) return undefined
  return km !== undefined && longKm !== undefined && longKm <= km ? { date, km, longKm } : undefined
}

function levelFromLink(value: string | null): LevelFromInputs | undefined {
  const [date, km, longKm, ...more] = (value ?? '').split(',')
  return more.length > 0 ? undefined : levelFrom(date, positive(km ?? null), positive(longKm ?? null))
}

export function toSearchParams(inputs: PlanInputs): URLSearchParams {
  const p = new URLSearchParams()
  if (inputs.raceSlug) {
    p.set('race', inputs.raceSlug)
    if (inputs.raceSnapshot) {
      p.set('km', String(inputs.raceSnapshot.distanceKm))
      p.set('date', inputs.raceSnapshot.date)
      if (inputs.raceSnapshot.name) p.set('name', inputs.raceSnapshot.name)
    }
  } else {
    if (inputs.distanceKm) p.set('km', String(inputs.distanceKm))
    if (inputs.raceDate) p.set('date', inputs.raceDate)
    if (inputs.raceName) p.set('name', inputs.raceName)
  }
  p.set('goal', String(Math.round(inputs.goalSeconds)))
  p.set('days', encodeDays(inputs.runDays))
  p.set('long', DAY_CODES[inputs.longRunDay])
  p.set('exp', inputs.experience.toLowerCase())
  if (inputs.currentWeeklyKm) p.set('now', String(inputs.currentWeeklyKm))
  if (inputs.strengthDays.length > 0) p.set('gym', encodeDays(inputs.strengthDays))
  if (inputs.planFrom) p.set('from', inputs.planFrom)
  if (inputs.startOn) p.set('start', inputs.startOn)
  if (inputs.version && inputs.version > 1) p.set('v', String(inputs.version))
  const { level, workouts, levelFrom: from } = levelInputs(inputs.version, inputs.level, inputs.workouts, inputs.levelFrom)
  if (level) p.set('lvl', LEVEL_CODES[level])
  if (workouts) p.set('work', LEVEL_CODES[workouts])
  if (from) p.set('lvlfrom', `${from.date},${from.km},${from.longKm}`)
  if (inputs.runWalk) p.set('rw', RUN_WALK_CODES[inputs.runWalk])
  if (inputs.holidays?.length) p.set('away', encodeHolidays(inputs.holidays))
  if (inputs.recent) {
    p.set('rk', String(inputs.recent.km))
    p.set('rt', String(Math.round(inputs.recent.seconds)))
    p.set('rd', inputs.recent.date)
  }
  if (inputs.replan) {
    p.set('re', inputs.replan.from)
    p.set('why', SETBACK_CODES[inputs.replan.setback])
    if (inputs.replan.recentWeeklyKm) p.set('last', String(inputs.replan.recentWeeklyKm))
    if (inputs.replan.goalSeconds) p.set('rg', String(Math.round(inputs.replan.goalSeconds)))
  }
  return p
}

// Short and readable: away=2026-11-23.2026-11-30.rest_2026-12-20.2026-12-28.light
const AWAY_CODES: Partial<Record<BreakActivity, string>> = { Rest: 'rest', LightRunning: 'light', MaintainFitness: 'steady' }

const encodeHolidays = (holidays: readonly PlannedHoliday[]) => holidays.map((h) => `${h.from}.${h.back}.${AWAY_CODES[h.activity ?? 'Rest'] ?? 'rest'}`).join('_')

function decodeHolidays(value: string | null): PlannedHoliday[] | undefined {
  const holidays = (value ?? '').split('_').flatMap((part): PlannedHoliday[] => {
    const [from = '', back = '', code] = part.split('.')
    const activity = (Object.keys(AWAY_CODES) as BreakActivity[]).find((a) => AWAY_CODES[a] === code)
    return ISO_DATE.test(from) && ISO_DATE.test(back) && back > from && activity ? [{ from, back, activity }] : []
  })
  return holidays.length > 0 ? holidays : undefined
}

const withGoal = (goalSeconds: number | null | undefined) => (goalSeconds ? { goalSeconds } : {})

/** The same plan with a new goal. A rebuilt plan remembers the goal it was rebuilt with. */
export function withNewGoal(inputs: PlanInputs, goalSeconds: number): PlanInputs {
  if (goalSeconds === inputs.goalSeconds) return inputs
  return { ...inputs, goalSeconds, replan: inputs.replan && { ...inputs.replan, goalSeconds: inputs.replan.goalSeconds ?? inputs.goalSeconds } }
}

function replanFrom(params: URLSearchParams): ReplanInputs | undefined {
  const from = params.get('re')
  const setback = (Object.keys(SETBACK_CODES) as Setback[]).find((s) => SETBACK_CODES[s] === params.get('why'))
  if (!from || !ISO_DATE.test(from) || !setback) return undefined
  const recentWeeklyKm = positive(params.get('last'))
  // Behind means "pick up from what I ran", so without that distance the replan is dropped, not guessed at.
  if (setback === 'Behind' && recentWeeklyKm === undefined) return undefined
  return { from, setback, recentWeeklyKm, ...withGoal(positive(params.get('rg'))) }
}

// A recent result is a distance, a time and a day, all or nothing: part of one is dropped, not guessed at.
function recentFrom(params: URLSearchParams): RecentResultInputs | undefined {
  const km = positive(params.get('rk'))
  const seconds = positive(params.get('rt'))
  const date = params.get('rd')
  return km !== undefined && seconds !== undefined && date !== null && ISO_DATE.test(date) ? { km, seconds, date } : undefined
}

// Version 1 is the default, so it never shows in a link. A version this app doesn't know yet is kept: the API then says
// the link is from a newer Taperday, rather than the plan quietly changing shape.
const generatorVersion = (value: string | null): number | undefined => {
  const n = positive(value)
  return n !== undefined && Number.isInteger(n) && n > 1 ? n : undefined
}

/** Returns null unless the link describes a complete plan. Anything malformed is dropped, not guessed at. */
export function fromSearchParams(params: URLSearchParams): PlanInputs | null {
  const goalSeconds = positive(params.get('goal'))
  const runDays = decodeDays(params.get('days'))
  const longRunDay = decodeDays(params.get('long'))[0]
  const raceSlug = params.get('race')?.trim() || undefined
  const distanceKm = positive(params.get('km'))
  const raceDate = params.get('date') ?? undefined

  const hasRace = raceSlug !== undefined || (distanceKm !== undefined && raceDate !== undefined && ISO_DATE.test(raceDate))
  if (!goalSeconds || !hasRace || runDays.length < 3 || !longRunDay || !runDays.includes(longRunDay)) {
    return null
  }

  const experience = EXPERIENCE.find((e) => e.toLowerCase() === params.get('exp')) ?? 'Regular'
  const planFrom = params.get('from') ?? undefined
  const startOn = params.get('start') ?? undefined
  const version = generatorVersion(params.get('v'))

  return {
    raceSlug,
    ...(raceSlug && distanceKm && raceDate && ISO_DATE.test(raceDate)
      ? { raceSnapshot: { name: params.get('name')?.slice(0, 120) || undefined, date: raceDate, distanceKm } } : {}),
    raceName: raceSlug ? undefined : params.get('name')?.slice(0, 120) || undefined,
    distanceKm: raceSlug ? undefined : distanceKm,
    raceDate: raceSlug ? undefined : raceDate,
    goalSeconds,
    runDays,
    longRunDay,
    currentWeeklyKm: positive(params.get('now')),
    experience,
    strengthDays: decodeDays(params.get('gym')).slice(0, 3),
    planFrom: planFrom && ISO_DATE.test(planFrom) ? planFrom : undefined,
    startOn: startOn && ISO_DATE.test(startOn) ? startOn : undefined,
    version,
    ...levelInputs(version, levelFromCode(params.get('lvl')), levelFromCode(params.get('work')), levelFromLink(params.get('lvlfrom'))),
    runWalk: (Object.keys(RUN_WALK_CODES) as Exclude<RunWalkMode, 'Auto'>[]).find((c) => RUN_WALK_CODES[c] === params.get('rw')),
    replan: replanFrom(params),
    recent: recentFrom(params),
    ...(params.has('away') ? { holidays: decodeHolidays(params.get('away')) } : {}),
  }
}

/** The inputs a saved plan was built from, ready to rebuild and to share as a link. */
export function fromRequest(request: GeneratePlanRequest): PlanInputs | null {
  const goalSeconds = parseTimeSpan(request.goalTime)
  if (!goalSeconds) return null
  const version = generatorVersion(request.version?.toString() ?? null)
  return {
    raceSlug: request.raceSlug ?? undefined,
    ...(request.raceSlug && request.distanceKm && request.raceDate
      ? { raceSnapshot: { name: request.raceName ?? undefined, date: request.raceDate, distanceKm: request.distanceKm } } : {}),
    raceName: request.raceName ?? undefined,
    distanceKm: request.distanceKm ?? undefined,
    raceDate: request.raceDate ?? undefined,
    goalSeconds,
    runDays: WEEK.filter((d) => request.runDays.includes(d)),
    longRunDay: request.longRunDay,
    currentWeeklyKm: request.currentWeeklyKm ?? undefined,
    experience: request.experience ?? 'Regular',
    strengthDays: WEEK.filter((d) => (request.strengthDays ?? []).includes(d)),
    planFrom: request.planFrom ?? undefined,
    startOn: request.startOn ?? undefined,
    version,
    ...levelInputs(version, request.level, request.workouts, levelFrom(request.levelFrom, request.levelFromKm ?? undefined, request.levelFromLongKm ?? undefined)),
    runWalk: explicitRunWalk(request.runWalk),
    replan:
      request.replanFrom && request.setback
        ? { from: request.replanFrom, setback: request.setback, recentWeeklyKm: request.recentWeeklyKm ?? undefined, ...withGoal(request.replanGoal ? parseTimeSpan(request.replanGoal) : null) }
        : undefined,
    recent: recentFromRequest(request),
    ...(request.holidays?.length ? { holidays: request.holidays } : {}),
  }
}

function recentFromRequest(request: GeneratePlanRequest): RecentResultInputs | undefined {
  const seconds = request.recentResultTime ? parseTimeSpan(request.recentResultTime) : null
  return request.recentResultKm && seconds && request.recentResultDate
    ? { km: request.recentResultKm, seconds, date: request.recentResultDate }
    : undefined
}

export function toRequest(inputs: PlanInputs): GeneratePlanRequest {
  const { level, workouts, levelFrom: from } = levelInputs(inputs.version, inputs.level, inputs.workouts, inputs.levelFrom)
  return {
    raceSlug: inputs.raceSlug ?? null,
    raceName: inputs.raceSlug ? inputs.raceSnapshot?.name ?? null : (inputs.raceName ?? null),
    distanceKm: inputs.raceSlug ? inputs.raceSnapshot?.distanceKm ?? null : (inputs.distanceKm ?? null),
    raceDate: inputs.raceSlug ? inputs.raceSnapshot?.date ?? null : (inputs.raceDate ?? null),
    goalTime: toTimeSpan(inputs.goalSeconds),
    runDays: inputs.runDays,
    longRunDay: inputs.longRunDay,
    currentWeeklyKm: inputs.currentWeeklyKm ?? null,
    experience: inputs.experience,
    strengthDays: inputs.strengthDays,
    planFrom: inputs.planFrom ?? null,
    startOn: inputs.startOn ?? null,
    version: inputs.version ?? null,
    // Left out below version 5, so an older plan's request is the one it always was.
    ...(level ? { level, workouts: workouts ?? null, levelFrom: from?.date ?? null, levelFromKm: from?.km ?? null, levelFromLongKm: from?.longKm ?? null } : {}),
    runWalk: inputs.runWalk ?? null,
    replanFrom: inputs.replan?.from ?? null,
    setback: inputs.replan?.setback ?? null,
    recentWeeklyKm: inputs.replan?.recentWeeklyKm ?? null,
    replanGoal: inputs.replan?.goalSeconds ? toTimeSpan(inputs.replan.goalSeconds) : null,
    recentResultKm: inputs.recent?.km ?? null,
    recentResultTime: inputs.recent ? toTimeSpan(inputs.recent.seconds) : null,
    recentResultDate: inputs.recent?.date ?? null,
    ...(inputs.holidays?.length ? { holidays: inputs.holidays } : {}),
  }
}
