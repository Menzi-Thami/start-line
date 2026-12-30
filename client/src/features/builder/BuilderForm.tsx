import { useEffect, useId, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { addDays, formatDate, formatDistance, formatDuration, formatPace, KM_PER_MILE, toKilometres, type Units } from '../../lib/format'
import { DEFAULT_LEVEL, LATEST_PLAN_VERSION, LEVELS_VERSION, RUN_WALK_VERSION, toRequest, withNewGoal, type PlanInputs } from '../../lib/plan-url'
import { SHORT_DAY, WEEK, type DayOfWeek, type Experience, type Race, type RunWalkMode, type TrainingLevel } from '../../lib/types'
import { DayChoice, DayPills, DurationInput, FieldError } from './controls'
import { DatePicker } from './DatePicker'
import { Holidays } from './Holidays'
import { holidayProblem, type HolidayDraft } from './holiday-rules'
import { durationSeconds, toDuration, type Duration } from './duration'
import { GoalEstimator } from './GoalEstimator'
import { GoalPreview } from './GoalPreview'
import type { PlanPreset } from '../journey/next-plan'
import { PlanTheatre } from './PlanTheatre'
import { RaceSearch } from './RaceSearch'
import { api } from '../../lib/api-client'
import { goalProblem } from './goal-limits'
import { suggestedGoals } from './goal-suggestions'
import { emptyRecent, recentDraft, recentInputs, type RecentDraft } from './recent-result'
import { useQuestionFrame } from './useQuestionFrame'
import { StepRail, type RailStep } from './StepRail'
import { samePlan, sameRace as isSameRace } from '../account/useCurrentPlan'
import { LevelChoice } from '../levels/LevelChoice'
import { planWords, withLevelOf, workoutsFor } from '../levels/level-words'
import { useLevelGuide } from '../levels/useLevelGuide'
import { WorkoutsChoice } from '../levels/WorkoutsChoice'
import './builder-navigation.css'

export type RacesState = { kind: 'loading' } | { kind: 'ready'; races: Race[] } | { kind: 'error'; message: string }

const OTHER = 'other'
const distanceText = (km: number, units: Units) => String(units === 'mi' ? Math.round(km / KM_PER_MILE * 1000) / 1000 : km)

/** Keep malformed input visible so a minus sign or pasted text can never become valid training data. */
const decimal = (value: string): number | null => {
  const text = value.trim()
  return /^(?:\d+(?:\.\d*)?|\.\d+)$/.test(text) && Number.isFinite(Number(text)) ? Number(text) : null
}

const SHORTCUTS = [
  { label: '5K', km: 5 },
  { label: '10K', km: 10 },
  { label: '15K', km: 15 },
  { label: 'Half', km: 21.0975 },
  { label: 'Marathon', km: 42.195 },
] as const

const EXPERIENCE: { value: Experience; title: string; note: string }[] = [
  { value: 'New', title: 'Fairly new', note: 'Under a year of regular running, or coming back from a break.' },
  { value: 'Regular', title: 'Regular', note: 'You run most weeks and have raced before.' },
  { value: 'Experienced', title: 'Experienced', note: 'Years of steady training and a few of these races behind you.' },
]

// Automatic decides from the goal, as the API does: on for a marathon of 5 h 30 min or slower and an ultra of 10 hours
// or more. Always and Never are the runner's call for any distance.
const RUN_WALK: { value: RunWalkMode; title: string; note: string }[] = [
  { value: 'Auto', title: 'Automatic', note: 'Recommended' },
  { value: 'On', title: 'Always', note: 'Walk breaks on long runs' },
  { value: 'Off', title: 'Never', note: 'Run all the way' },
]

export type FieldErrors = Partial<Record<'race' | 'distance' | 'date' | 'goal' | 'runDays' | 'longRunDay' | 'startOn' | 'currentKm' | 'level' | 'workouts' | 'strength' | 'holidays', string>>
type Field = keyof FieldErrors

type StartChoice = 'monday' | 'today' | 'day'

/** The Monday a plan starts on when the runner doesn't choose: today if it's a Monday, otherwise the next one. */
const nextMonday = (today: string) => addDays(today, (8 - new Date(`${today}T00:00:00Z`).getUTCDay()) % 7)

// One question per screen: race, goal, days, then review. Each field lives on exactly one step, so an error (ours or the
// server's) can send the runner straight back to the screen that needs fixing. How far they run now and how hard the plan is
// sit on Review itself, answered already; experience, run/walk, a recent race, workout difficulty and strength wait under its
// "More options", with defaults that suit most runners.
const STEPS = [
  { title: 'Which race?', hint: 'Choose your own goal or pick an upcoming race.', fields: ['race', 'distance', 'date'] },
  { title: 'What’s your goal time?', hint: 'Your goal sets your training paces.', fields: ['goal'] },
  { title: 'When can you run?', hint: 'Choose the days that work for you.', fields: ['runDays', 'longRunDay', 'startOn', 'holidays'] },
  { title: 'Check and build', hint: 'Review your choices before building.', fields: ['currentKm', 'level', 'workouts', 'strength'] },
] as const satisfies readonly { title: string; hint: string; fields: readonly Field[] }[]

/** The rail's markers, one per question; a sign-up screen in front adds its own. */
const RAIL: readonly RailStep[] = [
  { label: 'Race', icon: 'race' },
  { label: 'Goal', icon: 'goal' },
  { label: 'Days', icon: 'days' },
  { label: 'Review', icon: 'finish' },
]
const GATE_RAIL: RailStep = { label: 'Sign up', icon: 'account' }

/** The race being trained for, kept in view on Goal and Days. */
function PinnedRace({ name, date, km, units, today }: { name: string; date: string; km: number | null; units: Units; today: string }) {
  const [day, month] = formatDate(date, 'dayMonth').split(' ')
  const weeks = Math.max(0, Math.round((Date.parse(`${date}T00:00:00Z`) - Date.parse(`${today}T00:00:00Z`)) / (7 * 86_400_000)))
  return (
    <div className="builder-pinned-race" aria-label="Your race">
      <span className="builder-pinned-date" aria-hidden="true"><b>{day}</b><small>{month}</small></span>
      <span><strong>{name}</strong>{km ? `${formatDistance(km, units)} · ` : ''}{weeks === 1 ? '1 week to go' : `${weeks} weeks to go`}</span>
    </div>
  )
}

const LAST_STEP = STEPS.length - 1
const MORE_FIELDS: readonly Field[] = ['workouts', 'strength']

function firstStepWith(errors: FieldErrors): number | null {
  const index = STEPS.findIndex((step) => step.fields.some((field) => errors[field]))
  return index === -1 ? null : index
}

interface Props {
  races: RacesState
  onRetryRaces: () => void
  initial: PlanInputs | null
  units: Units
  busy: boolean
  serverErrors: FieldErrors
  today: string
  onSubmit: (inputs: PlanInputs) => void
  /** Shown above the first question only. */
  intro?: ReactNode
  /** Offered while changing the answers of a plan that's already built. */
  onCancel?: () => void
  /** Open the first-class beginner journey from the race builder. */
  onOpenBeginner?: () => void
  /** A new plan that follows on from a finished one: its answers are filled in, and the runner starts at the race. */
  preset?: PlanPreset | null
  /** Something to finish before the questions, like signing up. While present, it's the screen shown. */
  gate?: Gate
  /** These are the answers of the runner's saved plan, so time away is planned there (Plan a break), not here. */
  saved?: boolean
  /** The runner's saved plan, on screen or not. Undefined while it isn't known, so nothing is settled on it until it is. */
  current?: PlanInputs | null
  /** Leaves the answers for Change my plan, the one place a saved plan is made easier or harder. */
  onChangeLevel?: () => void
}

/** A screen in front of the questions that the wizard can't complete itself; it goes away when its job is done. */
export interface Gate {
  /** Changes when the gate's own content does, so each new state slides in. */
  key: string
  title: string
  hint: string
  body: ReactNode
}

interface Draft {
  race: string
  otherKm: string
  /** Preserve saved/preset kilometres when their display value is converted to miles. Typing clears this. */
  otherExactKm: number | null
  otherDate: string
  otherName: string
  goal: Duration
  runDays: DayOfWeek[]
  longRunDay: DayOfWeek | null
  experience: Experience
  currentKm: string
  strengthDays: DayOfWeek[]
  /** Run/walk on the long runs and race day: automatic unless the runner chose. */
  runWalk: RunWalkMode
  level: TrainingLevel
  /** A different level for the workouts only. Null: the same as the plan. */
  workouts: TrainingLevel | null
  /** When to start: the next Monday (as every plan before), today, or a day the runner picks. */
  start: StartChoice
  startOn: string
  /** A recent race or time trial, optional: it lets the coach say whether the goal is realistic. */
  recent: RecentDraft
  /** Known time away. Only for a plan that isn't saved yet: a saved one has Plan a break. */
  holidays: HolidayDraft[]
}

function draftFrom(initial: PlanInputs | null, units: Units, today: string): Draft {
  if (!initial) {
    return {
      race: '',
      otherKm: '',
      otherExactKm: null,
      otherDate: '',
      otherName: '',
      goal: { h: '', m: '', s: '' },
      runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'],
      longRunDay: 'Sunday',
      experience: 'Regular',
      currentKm: '',
      strengthDays: [],
      runWalk: 'Auto',
      level: DEFAULT_LEVEL,
      workouts: null,
      start: 'monday',
      startOn: '',
      recent: emptyRecent(),
      holidays: [],
    }
  }
  const fromKm = (km: number | undefined) => (km ? distanceText(km, units) : '')
  return {
    race: initial.raceSlug ?? OTHER,
    otherKm: fromKm(initial.distanceKm),
    otherExactKm: initial.distanceKm ?? null,
    otherDate: initial.raceDate ?? '',
    otherName: initial.raceName ?? '',
    goal: toDuration(initial.goalSeconds),
    runDays: initial.runDays,
    longRunDay: initial.longRunDay,
    experience: initial.experience,
    currentKm: fromKm(initial.currentWeeklyKm),
    strengthDays: initial.strengthDays,
    runWalk: initial.runWalk ?? 'Auto',
    level: initial.level ?? DEFAULT_LEVEL,
    workouts: initial.workouts ?? null,
    start: !initial.startOn ? 'monday' : initial.startOn === today ? 'today' : 'day',
    startOn: initial.startOn ?? '',
    recent: recentDraft(initial.recent, today),
    holidays: (initial.holidays ?? []).map((h) => ({ activity: 'Rest' as const, ...h })),
  }
}

/** The next plan's starting answers, over the usual blank ones. */
function draftFor(preset: PlanPreset, units: Units, today: string): Draft {
  return {
    ...draftFrom(null, units, today),
    race: OTHER,
    otherKm: distanceText(preset.distanceKm, units),
    otherExactKm: preset.distanceKm,
    otherDate: preset.raceDate,
    goal: toDuration(preset.goalSeconds),
    runDays: preset.runDays,
    longRunDay: preset.longRunDay,
    strengthDays: preset.strengthDays,
    experience: preset.experience,
    currentKm: preset.currentWeeklyKm ? distanceText(Math.round(units === 'mi' ? preset.currentWeeklyKm / KM_PER_MILE * 10 : preset.currentWeeklyKm * 10) / 10, 'km') : '',
    level: preset.level ?? DEFAULT_LEVEL,
    workouts: preset.workouts ?? null,
    start: 'day',
    startOn: preset.startOn,
    recent: recentDraft(preset.recent, today),
  }
}

function validate(draft: Draft, goalSeconds: number, today: string, raceDate: string | null, savedStart?: string, goalLimit?: string | null): FieldErrors {
  const found: FieldErrors = {}
  if (!draft.race) found.race = 'Choose a race, or add one manually.'
  if (draft.race === OTHER) {
    if (decimal(draft.otherKm) === null || Number(draft.otherKm) <= 0) found.distance = 'Enter a distance greater than 0, using digits and a decimal point.'
    if (!draft.otherDate) found.date = 'Enter the race date.'
  }
  if (goalSeconds <= 0) found.goal = 'Enter a goal time, or pick one of the starting points below.'
  else if (goalLimit) found.goal = goalLimit
  if (draft.runDays.length < 3) found.runDays = 'Pick at least three days. Two runs a week isn’t enough to build on.'
  if (!draft.longRunDay) found.longRunDay = 'Pick which of your days is the long run.'
  if (draft.longRunDay && draft.strengthDays.includes(draft.longRunDay)) found.strength = `Choose a strength day other than ${draft.longRunDay}. Your long-run day is reserved for running.`
  if (draft.currentKm.trim() && decimal(draft.currentKm) === null) found.currentKm = 'Enter 0 or more, using digits and a decimal point.'
  if (draft.start === 'day') {
    const latest = raceDate ? addDays(raceDate, -14) : null
    if (!draft.startOn) found.startOn = 'Pick the day you want to start.'
    else if (draft.startOn < today && draft.startOn !== savedStart) found.startOn = 'Pick today or a day after it.'
    else if (latest && draft.startOn > latest) found.startOn = 'Start at least two weeks before your race, so there’s a plan to follow.'
  }
  const away = holidayProblem(draft.holidays, today, raceDate)
  if (away) found.holidays = away
  return found
}

const onStep = (errors: FieldErrors, step: number): FieldErrors =>
  Object.fromEntries(Object.entries(errors).filter(([field]) => (STEPS[step]!.fields as readonly string[]).includes(field)))

const sameLevel = (a: PlanInputs, b: PlanInputs) =>
  JSON.stringify([a.version, a.level, a.workouts, a.levelFrom]) === JSON.stringify([b.version, b.level, b.workouts, b.levelFrom])

const dayList = (days: DayOfWeek[]) => WEEK.filter((d) => days.includes(d)).map((d) => SHORT_DAY[d]).join(', ')

/** Answers the runner changed from the defaults open "More options", so nothing set is out of sight. */
const hasMoreAnswers = (draft: Draft, today: string) =>
  draft.experience !== 'Regular' || draft.workouts !== null || draft.runWalk !== 'Auto' || draft.strengthDays.length > 0
  || recentInputs(draft.recent, today) !== undefined

/** New plans begin on the chosen date. */
function startSummary(draft: Draft, today: string): string {
  const day = draft.start === 'today' ? today : draft.start === 'day' ? draft.startOn : nextMonday(today)
  return day ? formatDate(day, 'long') : 'Pick a day'
}

/**
 * When to start: the next Monday (as every plan did before), today, or any day up to two weeks before the race. Weeks
 * run Monday to Sunday, so a start mid-week makes a short first week, and the summary says which day it is.
 */
function StartDay({ draft, today, raceDate, onChange, error }: {
  draft: Draft
  today: string
  raceDate: string | null
  onChange: (start: StartChoice, startOn: string) => void
  error?: string
}) {
  const id = useId()
  const monday = nextMonday(today)
  const options: { value: StartChoice; title: string; note: string }[] = [
    { value: 'monday', title: monday === today ? 'Today' : 'Next Monday', note: formatDate(monday) },
    ...(monday === today ? [] : [{ value: 'today' as const, title: 'Today', note: `${formatDate(today)}: a short first week` }]),
    { value: 'day', title: 'Another day', note: 'Up to two weeks before your race' },
  ]

  return (
    <fieldset className="field" style={{ border: 0, padding: 0 }}>
      <legend className="field-label">When do you want to start?</legend>
      <p className="field-help">If your race is far away, your plan starts with a few easy weeks.</p>
      <div className="segmented" role="radiogroup" aria-label="When to start">
        {options.map((o) => (
          <label className="segment" key={o.value}>
            <input type="radio" name={`${id}-start`} checked={draft.start === o.value} onChange={() => onChange(o.value, o.value === 'day' ? draft.startOn : '')} />
            <strong>{o.title}</strong>
            <span>{o.note}</span>
          </label>
        ))}
      </div>
      {draft.start === 'day' && (
        <div className="field" style={{ marginTop: 'var(--space-3)' }}>
          <label className="field-label" htmlFor={`${id}-date`}>
            Start on
          </label>
          <DatePicker
            id={`${id}-date`}
            value={draft.startOn}
            onChange={(d) => onChange('day', d)}
            min={today}
            max={raceDate ? addDays(raceDate, -14) : undefined}
            today={today}
            invalid={!!error}
            describedBy={error ? `${id}-error` : undefined}
          />
        </div>
      )}
      <FieldError id={`${id}-error`} message={error} />
    </fieldset>
  )
}

export function BuilderForm({ races, onRetryRaces, initial: startingFrom, units, busy, serverErrors, today, onSubmit, intro, onCancel, gate, onOpenBeginner, preset, saved: editingSaved = false, current: currentPlan, onChangeLevel }: Props) {
  // Latch the plan being edited: saving takes it off the screen behind the form, and if the save is refused the form must
  // still know which plan these answers belong to, or it would rebuild the runner's plan as a new one.
  const [initial] = useState(startingFrom)
  // The account can say so after the form has opened, and saving takes the plan off the screen: once known, it stays known.
  const [saved, setSaved] = useState(editingSaved)
  if (editingSaved && !saved) setSaved(true)
  const creatingPlan = initial === null
  const id = useId()
  const [draft, setDraft] = useState<Draft>(() => preset && !initial ? draftFor(preset, units, today) : draftFrom(initial, units, today))
  const [opened] = useState(draft)
  const [askToLeave, setAskToLeave] = useState(false)
  const levelLink = useRef<HTMLButtonElement>(null)
  const [moreOpen, setMoreOpen] = useState(() => hasMoreAnswers(draft, today) || (!!preset && !initial) || MORE_FIELDS.some((field) => serverErrors[field]))
  const [clientErrors, setClientErrors] = useState<FieldErrors>({})
  // Changing an existing plan opens on the summary: every answer is already there.
  const [step, setStep] = useState(() => firstStepWith(serverErrors) ?? (initial ? LAST_STEP : 0))
  const [direction, setDirection] = useState<'forward' | 'back' | null>(null)
  const [seenServerErrors, setSeenServerErrors] = useState(serverErrors)
  const titleRef = useRef<HTMLHeadingElement>(null)
  const manualChoiceRef = useRef<HTMLInputElement>(null)
  const manualNameRef = useRef<HTMLInputElement>(null)
  const focusManualName = useRef(false)
  useEffect(() => {
    if (draft.race === OTHER && focusManualName.current) {
      manualNameRef.current?.focus()
      focusManualName.current = false
    }
  }, [draft.race])
  const set = <K extends keyof Draft>(key: K, value: Draft[K]) => setDraft((d) => ({ ...d, [key]: value }))
  // A different race from the saved plan's starts fresh: a start day already in the past (the old plan's) moves to today,
  // so the runner is never stopped by a date they didn't choose for this race.
  const pickRace = (race: string) => setDraft((d) => ({
    ...d,
    race,
    ...(initial && race !== (initial.raceSlug ?? OTHER) && d.start === 'day' && d.startOn < today ? { start: 'today' as const, startOn: '' } : {}),
  }))

  // The server turned the plan down: go back to the first screen it complained about.
  if (serverErrors !== seenServerErrors) {
    setSeenServerErrors(serverErrors)
    const target = firstStepWith(serverErrors)
    if (MORE_FIELDS.some((field) => serverErrors[field])) setMoreOpen(true)
    if (target !== null && target !== step) {
      setDirection(target > step ? 'forward' : 'back')
      setStep(target)
    }
  }

  // Once a gate has been shown it stays in the step count, so finishing it reads as progress ("Step 2 of 5").
  const gateKey = gate?.key ?? null
  const [seenGateKey, setSeenGateKey] = useState(gateKey)
  const [gateCounted, setGateCounted] = useState(gateKey !== null)
  if (gateKey !== seenGateKey) {
    setSeenGateKey(gateKey)
    if (gateKey !== null) setGateCounted(true)
    setDirection(gateKey === null || seenGateKey !== null ? 'forward' : 'back')
  }
  const offset = gateCounted ? 1 : 0
  const totalSteps = STEPS.length + offset
  const position = gate ? 0 : step + offset
  const { formRef, frameHeight } = useQuestionFrame(step, gateKey)

  // Move focus to each new screen so keyboard and screen-reader users land on it, but not on first load.
  useEffect(() => {
    if (direction) titleRef.current?.focus()
  }, [step, direction, gateKey])

  const catalogue = races.kind === 'ready' ? races.races : []
  // Races found by searching (or a saved plan's race that isn't a headline one) sit beside the rack's.
  const [searchedRaces, setSearchedRaces] = useState<Race[]>([])
  const snapshot = initial?.raceSnapshot
  const retainedRace: Race | undefined = initial?.raceSlug && snapshot ? {
    slug: initial.raceSlug, name: snapshot.name ?? 'Your saved race', date: snapshot.date, distanceKm: snapshot.distanceKm,
    location: 'Saved with your plan', summary: 'Race details retained with your plan.', website: null,
    dateStatus: 'Provisional', distanceConfirmed: false, major: false,
  } : undefined
  const retained = retainedRace && !catalogue.some(r => r.slug === retainedRace.slug) && !searchedRaces.some(r => r.slug === retainedRace.slug) ? retainedRace : undefined
  const knownRaces = [...catalogue, ...searchedRaces.filter((r) => !catalogue.some((c) => c.slug === r.slug)), ...(retained ? [retained] : [])]
  const chosenRace = knownRaces.find((r) => r.slug === draft.race)
  const rememberRace = (race: Race) => setSearchedRaces((current) => (current.some((r) => r.slug === race.slug) ? current : [...current, race]))
  // A plan built for a searched-for race comes back with only its slug: look the race up so its date and distance show.
  const lookUp = races.kind === 'ready' && draft.race !== OTHER && draft.race !== ''
    && !catalogue.some(r => r.slug === draft.race) && !searchedRaces.some(r => r.slug === draft.race) ? draft.race : null
  useEffect(() => {
    if (!lookUp) return
    const controller = new AbortController()
    api.race(lookUp, controller.signal).then(rememberRace).catch(() => undefined)
    return () => controller.abort()
  }, [lookUp])
  const manualKm = Number(draft.otherKm) > 0 ? draft.otherExactKm ?? toKilometres(Number(draft.otherKm), units) : null
  const targetKm = chosenRace?.distanceKm ?? (draft.race === OTHER ? manualKm : null)
  const goalSeconds = durationSeconds(draft.goal)
  // Checked as the wheels turn: an elite or impossible goal is flagged at once, and Continue stays on this step.
  const goalLimit = targetKm && goalSeconds > 0 ? goalProblem(targetKm, goalSeconds, units) : null
  const errors: FieldErrors = { ...serverErrors, ...clientErrors }
  const stepErrors = Object.values(onStep(errors, step)).filter(Boolean)

  const raceDate = chosenRace?.date ?? (draft.race === OTHER && draft.otherDate ? draft.otherDate : null)
  const pacePreview = targetKm && goalSeconds > 0 ? `That’s ${formatPace(goalSeconds / targetKm, units)} on average.` : undefined

  const setRunDays = (days: DayOfWeek[]) =>
    setDraft((d) => ({ ...d, runDays: days, longRunDay: d.longRunDay && days.includes(d.longRunDay) ? d.longRunDay : null }))

  const goTo = (next: number, keepErrors: FieldErrors = {}) => {
    setClientErrors(keepErrors)
    if (MORE_FIELDS.some((field) => keepErrors[field])) setMoreOpen(true)
    setDirection(next > step ? 'forward' : 'back')
    setStep(next)
  }

  const isDraftRace = (plan: PlanInputs) => draft.race !== '' && isSameRace(draft.race === OTHER ? { raceName: draft.otherName, raceDate: draft.otherDate } : { raceSlug: draft.race }, plan)
  const sameRace = initial !== null && isDraftRace(initial)
  // The runner's saved plan for this race, however they came to these answers. It's made easier or harder in Change my plan,
  // where the new weeks are shown first, so here it keeps its version and level. A plan that's only a link has nothing to
  // lose, so it's changed here; one from before levels keeps the shape it had.
  const own = currentPlan === undefined ? (saved && sameRace ? initial : null) : currentPlan && isDraftRace(currentPlan) ? currentPlan : null
  const shapedBy = own ?? (sameRace ? initial : null)
  const version = shapedBy ? shapedBy.version : LATEST_PLAN_VERSION
  // The first versions have no run/walk.
  const olderPlan = (version ?? 1) < RUN_WALK_VERSION
  const choosesLevel = !own && (version ?? 1) >= LEVELS_VERSION

  // Change my plan shows the plan that's saved. The level is chosen there, so a different one here is nothing to lose.
  const changeLevel = () => {
    const unsaved = JSON.stringify(draft) !== JSON.stringify(opened)
      || !!own && (!initial || !samePlan(withLevelOf(toRequest(initial), toRequest(own)), toRequest(own)))
    if (unsaved) setAskToLeave(true)
    else onChangeLevel?.()
  }

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (step === 0 && !draft.race) {
      titleRef.current?.focus()
      return
    }
    // Compare the actual form answers, so adding strength preserves a saved plan's historical metadata too.
    const strengthOnly = initial !== null && (!own || sameLevel(own, initial)) && JSON.stringify({ ...draft, strengthDays: [] }) === JSON.stringify({ ...draftFrom(initial, units, today), strengthDays: [] })
    const found = validate(draft, goalSeconds, today, raceDate, sameRace ? initial?.startOn : undefined, goalLimit)

    if (step < LAST_STEP) {
      const here = onStep(found, step)
      if (Object.keys(here).length > 0) {
        setClientErrors(here)
        if (MORE_FIELDS.some((field) => here[field])) setMoreOpen(true)
        titleRef.current?.focus()
        return
      }
      goTo(step + 1)
      return
    }

    const target = firstStepWith(found)
    if (target !== null || !draft.longRunDay) {
      goTo(target ?? 2, found)
      return
    }

    setClientErrors({})
    if (strengthOnly && initial) {
      onSubmit({ ...initial, strengthDays: draft.strengthDays })
      return
    }
    onSubmit(answers(draft.longRunDay))
  }

  const answers = (longRunDay: DayOfWeek): PlanInputs => {
    const currentKm = Number(draft.currentKm)
    const level = choosesLevel ? draft.level : shapedBy?.level
    const workouts = choosesLevel ? workoutsFor(draft.level, draft.workouts) ?? undefined : shapedBy?.workouts
    // Where an earlier change took over belongs to the level it was made for.
    const levelFrom = level === shapedBy?.level && workouts === shapedBy?.workouts ? shapedBy?.levelFrom : undefined
    return {
      raceSlug: draft.race === OTHER ? undefined : draft.race,
      ...(initial?.raceSnapshot && chosenRace && draft.race === initial.raceSlug
        ? { raceSnapshot: { name: chosenRace.name, date: chosenRace.date, distanceKm: chosenRace.distanceKm } } : {}),
      raceName: draft.race === OTHER ? draft.otherName.trim() || undefined : undefined,
      distanceKm: draft.race === OTHER ? manualKm ?? undefined : undefined,
      raceDate: draft.race === OTHER ? draft.otherDate : undefined,
      goalSeconds,
      runDays: draft.runDays,
      longRunDay,
      currentWeeklyKm: currentKm > 0 ? toKilometres(currentKm, units) : undefined,
      experience: draft.experience,
      strengthDays: draft.strengthDays,
      planFrom: sameRace ? initial?.planFrom ?? today : today,
      // Editing availability does not silently restart training or upgrade a historical generator.
      version,
      ...(level ? { level, workouts, levelFrom } : {}),
      replan: sameRace && initial ? withNewGoal(initial, goalSeconds).replan : undefined,
      recent: recentInputs(draft.recent, today),
      // A visible 'Next Monday' is an actual start-date choice, not an omitted
      // field. Preserve null for historical plans being edited without a new start.
      startOn: draft.start === 'today' ? today : draft.start === 'day' ? draft.startOn
        : sameRace && !initial?.startOn ? undefined : nextMonday(today),
      runWalk: draft.runWalk === 'Auto' ? undefined : draft.runWalk,
      ...(draft.holidays.length > 0 ? { holidays: draft.holidays } : {}),
    }
  }

  // Only answers that could be built are worth a read on the goal.
  const preview = step === LAST_STEP && !gate && draft.longRunDay
    && Object.keys(validate(draft, goalSeconds, today, raceDate, sameRace ? initial?.startOn : undefined, goalLimit)).length === 0
    ? toRequest(answers(draft.longRunDay)) : null
  const { guide, working } = useLevelGuide(choosesLevel ? preview : null)
  const addResult = () => {
    setMoreOpen(true)
    requestAnimationFrame(() => document.getElementById('recent-distance')?.focus())
  }

  const current = STEPS[step]!
  const otherKm = Number(draft.otherKm)
  const raceSummary = chosenRace
    ? `${chosenRace.name}, ${formatDate(chosenRace.date, 'long')}`
    : `${draft.otherName.trim() || 'Your race'}: ${otherKm > 0 ? formatDistance(toKilometres(otherKm, units), units) : '?'}${
        draft.otherDate ? `, ${formatDate(draft.otherDate, 'long')}` : ''
      }`

  const reviewRow = (label: string, value: ReactNode, target: number) => (
    <div className="review-row">
      <dt>{label}</dt>
      <dd><span>{value}</span>
        <button type="button" className="link-button" onClick={() => goTo(target)} aria-label={`Change ${label.toLowerCase()}`}>
          Change
        </button>
      </dd>
    </div>
  )

  const slide = `wizard-panel${direction ? ` slide-${direction}` : ''}`

  return (
    <div className="builder wizard">
      {busy && <div className="plan-build-overlay"><PlanTheatre /></div>}
      {position === 0 && intro}
      {creatingPlan && step === 0 && !gate && <section className="panel" aria-label="Start running with Couch to 5K"><h2>Brand new to running?</h2><p>Try our gentle nine-week Couch to 5K run/walk programme before choosing a race goal.</p><button type="button" className="button button-quiet" onClick={() => onOpenBeginner?.()} disabled={!onOpenBeginner}>Open Couch to 5K</button></section>}

      {/* The rail shows the way; "Step N of M" (here on a gate, in the action bar on a question) is the one spoken marker.
          Back, done markers and Review's Change links move between steps. */}
      <div className="wizard-progress">
        <StepRail steps={offset ? [GATE_RAIL, ...RAIL] : RAIL} current={position} onPick={(i) => goTo(i - offset)} canPick={(i) => !gate && i >= offset} />
        {gate && <p className="wizard-count">Step {position + 1} of {totalSteps}</p>}
        {onCancel && !gate && (
          <button type="button" className="link-button wizard-cancel" onClick={onCancel}>
            Back to your plan
          </button>
        )}
      </div>

      <div className="wizard-viewport">
        {gate ? (
          <section key={`gate-${gate.key}`} className={slide} aria-labelledby={`${id}-title`}>
            <h2 className="wizard-title" id={`${id}-title`} ref={titleRef} tabIndex={-1}>
              {gate.title}
            </h2>
            <p className="wizard-hint">{gate.hint}</p>
            {gate.body}
          </section>
        ) : (
          <form ref={formRef} className="plan-builder-flow" data-race-step={step === 0 || undefined} data-race-selected={step === 0 && !!draft.race || undefined} data-framed={frameHeight != null || undefined} style={frameHeight != null ? { height: frameHeight } : undefined} onSubmit={submit} noValidate aria-label="Build your plan">
            <section key={step} className={`${slide} wizard-question`} aria-labelledby={`${id}-title`} tabIndex={frameHeight != null ? 0 : undefined}>
              <h2 className="wizard-title" id={`${id}-title`} ref={titleRef} tabIndex={-1}>
                {current.title}
              </h2>
              <p className="wizard-hint">{current.hint}</p>
              {(step === 1 || step === 2) && raceDate && (
                <PinnedRace name={chosenRace?.name ?? (draft.otherName.trim() || 'Your race')} date={raceDate} km={targetKm} units={units} today={today} />
              )}

              {stepErrors.length > 0 && (
                <div className="form-errors" role="alert">
                  <h3>{stepErrors.length === 1 ? 'One thing to fix' : 'A few things to fix'}</h3>
                  <ul>
                    {stepErrors.map((message) => (
                      <li key={message}>{message}</li>
                    ))}
                  </ul>
                </div>
              )}
    
              {step === 0 && (
                <>
                  {preset && !initial && <p className="field-help">Your goal and training days are filled in from your last plan. Pick your next race, or keep this date as your own target.</p>}
                  <div className="choice-list" role="radiogroup" aria-label="Race" aria-describedby={errors.race ? 'race-error' : undefined}>
                    <label className="choice choice-other">
                      <input ref={manualChoiceRef} type="radio" name="race" value={OTHER} checked={draft.race === OTHER} onChange={() => pickRace(OTHER)} />
                      <span className="choice-name">Add a race manually</span>
                      <span className="choice-meta">Not in the catalogue? Enter its name, date and distance — or set your own running goal.</span>
                    </label>
                    {draft.race !== OTHER && <>
                    {races.kind === 'loading' && [0, 1, 2].map((i) => <div className="skeleton" key={i} aria-hidden="true" />)}
                    {races.kind === 'loading' && <span className="visually-hidden">Loading races…</span>}
    
                    {races.kind === 'error' && (
                      <div className="error-panel">
                        <strong>We couldn’t load the race list.</strong>
                        <p>{races.message} You can still add your race manually.</p>
                        <button type="button" className="button button-quiet" onClick={onRetryRaces} style={{ marginTop: 'var(--space-3)' }}>
                          Try again
                        </button>
                      </div>
                    )}
    
                    {catalogue.length > 0 && (
                      // The race rack (the headline races): bibs hang from hooks on a rail and sway. The label stays put; only its card
                      // swings, and the radio underneath does the work for keyboards and screen readers.
                      <div className="race-rack">
                        {catalogue.map((race, i) => (
                          <label className="race-bib" key={race.slug}>
                            <input type="radio" name="race" value={race.slug} checked={draft.race === race.slug} onChange={() => pickRace(race.slug)} />
                            <span className={`bib-card bib-colour-${i % 4}`} style={{ animationDelay: `-${(i * 1.1).toFixed(1)}s` }}>
                              <span className="choice-date mono">
                                {formatDate(race.date, 'dayMonth')} <small>{formatDate(race.date, 'year')}</small>
                              </span>
                              <span className="choice-name">{race.name}</span>
                              <span className="choice-meta">
                                {race.distanceConfirmed ? '' : 'About '}
                                {formatDistance(race.distanceKm, units)} · {race.location}
                              </span>
                            </span>
                          </label>
                        ))}
                      </div>
                    )}

                    {races.kind !== 'loading' && (
                      <RaceSearch
                        units={units}
                        selected={draft.race}
                        selectedRace={searchedRaces.find((r) => r.slug === draft.race) ?? retained}
                        onManual={(name) => {
                          focusManualName.current = true
                          set('otherName', name)
                          pickRace(OTHER)
                        }}
                        onPick={(race) => {
                          rememberRace(race)
                          pickRace(race.slug)
                        }}
                      />
                    )}
                    </>}
                  </div>
                  <FieldError id="race-error" message={errors.race} />
    
                  {draft.race === OTHER && (
                    <div className="manual-race-editor">
                      <button type="button" className="link-button" onClick={() => { pickRace(''); manualChoiceRef.current?.focus() }}>Browse the catalogue instead</button>
                      <div className="field">
                        <label className="field-label" htmlFor="race-name">Name <span className="field-help">(optional)</span></label>
                        <input ref={manualNameRef} id="race-name" className="input" maxLength={100} placeholder="e.g. My local 15K" value={draft.otherName} onChange={(e) => set('otherName', e.target.value)} />
                      </div>
                      <div className="field">
                        <span className="field-label" id="distance-label">
                          Distance ({units})
                        </span>
                        <div className="pills" role="group" aria-labelledby="distance-label">
                          {SHORTCUTS.map((s) => {
                            const value = distanceText(s.km, units)
                            return (
                              <label className="pill" key={s.label}>
                                <input type="radio" name="distance-shortcut" checked={manualKm === s.km} onChange={() => setDraft(d => ({ ...d, otherKm: value, otherExactKm: s.km }))} />
                                {s.label}
                              </label>
                            )
                          })}
                        </div>
                        <input
                          className="input"
                          aria-labelledby="distance-label"
                          inputMode="decimal"
                          placeholder={`Or type it, e.g. ${units === 'mi' ? '35' : '56'}`}
                          value={draft.otherKm}
                          aria-invalid={errors.distance ? true : undefined}
                          aria-describedby={errors.distance ? 'distance-error' : undefined}
                          onChange={(e) => setDraft(d => ({ ...d, otherKm: e.target.value, otherExactKm: null }))}
                        />
                        <FieldError id="distance-error" message={errors.distance} />
                      </div>
                        <div className="field">
                          <label className="field-label" htmlFor="race-date">
                            Race date
                          </label>
                          <DatePicker
                            id="race-date"
                            value={draft.otherDate}
                            onChange={(d) => set('otherDate', d)}
                            min={addDays(today, 14)}
                            max={addDays(today, 2 * 365)}
                            today={today}
                            invalid={!!errors.date}
                            describedBy={errors.date ? 'date-error' : undefined}
                          />
                          <FieldError id="date-error" message={errors.date} />
                        </div>
                    </div>
                  )}
                </>
              )}
    
              {step === 1 && (
                <>
                  <DurationInput legend="Goal finish time" value={draft.goal} onChange={(v) => { set('goal', v); setClientErrors(({ goal: _old, ...rest }) => rest) }} error={goalLimit ?? errors.goal} help={goalLimit ? undefined : pacePreview} />
                  {/* Nobody should have to pick a time cold: three everyday starting points, one tap each. */}
                  {targetKm && (
                    <div className="goal-suggestions" role="group" aria-label="Suggested goal times">
                      <p className="field-label">Not sure? Start from one of these</p>
                      <div className="goal-suggestion-row">
                        {suggestedGoals(targetKm).map((goal) => (
                          <button key={goal.id} type="button" className="chip-button goal-suggestion" aria-pressed={goalSeconds === goal.seconds}
                            onClick={() => { set('goal', toDuration(goal.seconds)); setClientErrors(({ goal: _old, ...rest }) => rest) }}>
                            <span className="goal-suggestion-label">{goal.label}</span>
                            <strong className="mono">{formatDuration(goal.seconds)}</strong>
                            <span className="goal-suggestion-pace">{formatPace(goal.seconds / targetKm, units)}</span>
                          </button>
                        ))}
                      </div>
                      <p className="field-help">You can change it any time. Your plan’s paces follow your goal.</p>
                    </div>
                  )}
                </>
              )}
    
              {step === 2 && (
                <>
                  <DayPills legend="Which days can you run?" hint="Three to seven." selected={draft.runDays} onChange={setRunDays} error={errors.runDays} />
                  <DayChoice
                    legend="Which one is your long run?"
                    days={draft.runDays}
                    value={draft.longRunDay}
                    onChange={(d) => set('longRunDay', d)}
                    error={errors.longRunDay}
                  />
                  <StartDay
                    draft={draft}
                    today={today}
                    raceDate={raceDate}
                    onChange={(start, startOn) => setDraft((d) => ({ ...d, start, startOn }))}
                    error={errors.startOn}
                  />
                  {(!saved || draft.holidays.length > 0) && <Holidays holidays={draft.holidays} today={today} raceDate={raceDate} onChange={(next) => set('holidays', next)} error={errors.holidays} />}
                </>
              )}
    
              {step === LAST_STEP && (
                <>
                  <dl className="review">
                    {reviewRow('Race', raceSummary, 0)}
                    {reviewRow('Goal', `${formatDuration(goalSeconds)}${pacePreview ? `. ${pacePreview}` : ''}`, 1)}
                    {reviewRow('Days', `${dayList(draft.runDays)}. Long run on ${draft.longRunDay ?? '?'}.`, 2)}
                    {reviewRow('Preferred start', startSummary(draft, today), 2)}
                    {draft.holidays.length > 0 && reviewRow('Holidays', draft.holidays.map((h) => `${formatDate(h.from)} to ${formatDate(addDays(h.back, -1))}`).join(', '), 2)}
                  </dl>
                  <div className="field">
                    <label className="field-label" htmlFor="current-km">
                      How many {units === 'mi' ? 'miles' : 'kilometres'} do you run in a normal week? <span className="field-help">(optional)</span>
                    </label>
                    <input
                      id="current-km"
                      className="input"
                      inputMode="decimal"
                      value={draft.currentKm}
                      onChange={(e) => set('currentKm', e.target.value)}
                      aria-invalid={errors.currentKm ? true : undefined}
                      aria-describedby={errors.currentKm ? 'current-km-help km-error' : 'current-km-help'}
                      style={{ maxWidth: '10rem' }}
                    />
                    <p className="field-help" id="current-km-help">
                      {!preset || initial ? 'Leave it blank if you’re not sure. We’ll start gently.'
                        : preset.currentWeeklyKm ? 'This is about what you recorded each week before your race. Your next plan starts from here, so change it if it isn’t right.'
                        : 'Too few of your runs had a distance to fill this in. Add a rough figure so your next plan doesn’t start too hard.'}
                    </p>
                    <FieldError id="km-error" message={errors.currentKm} />
                  </div>
                  {choosesLevel && (
                    <LevelChoice value={draft.level} onChange={(level) => set('level', level)} units={units} levels={guide?.levels} working={working}
                      suggestion={guide?.suggested ? { level: guide.suggested, reason: guide.reason } : null} error={errors.level} />
                  )}
                  {own && (
                    <div className="level-saved">
                      <p>
                        {own.level ? <><strong>{planWords(own.level, own.workouts)}.</strong> To change it, use </> : 'To choose how hard your plan is, use '}
                        {onChangeLevel ? <button ref={levelLink} type="button" className="link-button" onClick={changeLevel}>Change my plan</button> : 'Change my plan'}.
                      </p>
                      {askToLeave && (
                        <div role="group" aria-label="Changes you haven’t saved">
                          <p role="alert">Your changes here aren’t saved yet. To keep them, choose Build my plan{saved ? ' first' : ', then Update my plan'}.</p>
                          <div className="submit-row">
                            <button type="button" className="button button-quiet" onClick={() => { setAskToLeave(false); levelLink.current?.focus() }}>Keep my changes</button>
                            <button type="button" className="button button-quiet" onClick={onChangeLevel}>Leave without saving</button>
                          </div>
                        </div>
                      )}
                      {own.levelFrom && own.levelFrom.date > today && (
                        <p className="field-help">You changed how hard your plan is this week, so other changes start on {formatDate(own.levelFrom.date, 'long')} too.</p>
                      )}
                      <FieldError id="level-error" message={errors.level ?? errors.workouts} />
                    </div>
                  )}
                  {preview && <GoalPreview request={preview} onAddResult={addResult} onUseGoal={(seconds) => set('goal', toDuration(seconds))} />}
                  {/* Optional answers with sensible defaults: a runner can build without opening this. */}
                  <details className="disclosure builder-more" open={moreOpen} onToggle={(event) => setMoreOpen(event.currentTarget.open)}>
                    <summary>More options</summary>
                    <fieldset className="field" style={{ border: 0, padding: 0 }}>
                      <legend className="field-label">Your running</legend>
                      <div className="segmented" role="radiogroup" aria-label="Running experience">
                        {EXPERIENCE.map((e) => (
                          <label className="segment" key={e.value}>
                            <input type="radio" name="experience" checked={draft.experience === e.value} onChange={() => set('experience', e.value)} />
                            <strong>{e.title}</strong>
                            <span>{e.note}</span>
                          </label>
                        ))}
                      </div>
                    </fieldset>
                    {choosesLevel && <WorkoutsChoice value={draft.workouts} onChange={(workouts) => set('workouts', workouts)} error={errors.workouts} />}
                    <fieldset className="field" style={{ border: 0, padding: 0 }}>
                      <legend className="field-label">Run/walk</legend>
                      <p className="field-help" id={`${id}-run-walk-help`}>
                        Short walking breaks on long runs and race day; Automatic adds them for slower marathons and ultras.
                      </p>
                      <div className="segmented" role="radiogroup" aria-label="Run/walk" aria-describedby={`${id}-run-walk-help`}>
                        {RUN_WALK.map((r) => (
                          <label className="segment" key={r.value}>
                            <input type="radio" name="run-walk" checked={draft.runWalk === r.value} onChange={() => set('runWalk', r.value)} />
                            <strong>{r.title}</strong>
                            <span>{r.note}</span>
                          </label>
                        ))}
                      </div>
                      {olderPlan && <p className="field-help">Your plan was built before run/walk was added, so it keeps the sessions it had.</p>}
                    </fieldset>
                    <div className="field">
                      <p className="field-label">A recent race <span className="field-help">(optional)</span></p>
                      <p className="field-help">A race or time trial from the last six weeks lets the coach check your goal; it never changes your plan.</p>
                      <GoalEstimator targetKm={targetKm} value={draft.recent} onChange={(v) => set('recent', v)} onUse={(seconds) => set('goal', toDuration(seconds))} />
                    </div>
                    <DayPills
                      legend="Strength and mobility days"
                      hint={`Up to three, on any day but ${draft.longRunDay ?? 'your long-run day'}.`}
                      selected={draft.strengthDays}
                      onChange={(d) => set('strengthDays', d)}
                      max={3}
                      disabledDays={draft.longRunDay ? [draft.longRunDay] : []}
                      error={errors.strength}
                    />
                  </details>
                </>
              )}
            </section>
    
            <div className="wizard-nav" role="group" aria-label="Plan builder actions">
              {step > 0 ? (
                <button type="button" className="button button-quiet" onClick={() => goTo(step - 1)}>
                  Back
                </button>
              ) : (
                <span />
              )}
              <p className="wizard-count">Step {position + 1} of {totalSteps}</p>
              <button type="submit" className="button button-primary" disabled={busy} aria-busy={busy}
                onClick={(event) => { if (event.detail > 1) event.preventDefault() }}>
                {step === 0 && !draft.race ? 'Choose a race' : step < LAST_STEP ? 'Continue' : busy ? 'Building your plan…' : 'Build my plan'}
              </button>
            </div>
          </form>
        )}
      </div>
    </div>
  )
}
