import { useRef, useState } from 'react'
import type { Units } from '../../lib/format'
import type { TrainingPlan } from '../../lib/types'
import { RemainingWeekAdjustment, type RemainingWeekActions } from '../coaching/RemainingWeekAdjustment'
import { LevelSwitch, type LevelActions } from '../levels/LevelSwitch'
import { ChangedDays, LifeHappens, type LifeChoice, type LifeHappensActions } from './LifeHappens'
import { PlanBreakForm, PlannedBreaks, type BreakActions } from './PlanBreak'
import { ReplanBanner, ReplanForm, type ReplanAction } from './Replan'
import { canReplan } from './plan-math'

type Choice = LifeChoice | 'break' | 'week' | 'rebuild' | 'level'

const LIFE: readonly { value: LifeChoice; label: string }[] = [
  { value: 'MissedRun', label: 'Missed a run' },
  { value: 'ShortOnTime', label: 'Short on time' },
  { value: 'Travelling', label: 'Travelling' },
  { value: 'Unwell', label: 'Feeling unwell' },
]

interface Props {
  plan: TrainingPlan
  today: string
  units: Units
  /** Day-to-day changes to a saved plan. Without them (a plan from a link) only a rebuild is offered. */
  life?: LifeHappensActions
  /** Planned time off, for a saved plan. */
  breaks?: BreakActions
  /** Opens straight on Plan a break, from the day the runner was looking at. */
  breakFrom?: string
  /** An easier rest of this week, for a saved plan. */
  week?: Partial<RemainingWeekActions>
  /** An easier or harder plan from next week on, for a saved plan. */
  levels?: LevelActions
  /** Opens straight on Make it easier or harder, from the plan's answers. */
  openLevels?: boolean
  onReplan?: ReplanAction
  onUseGoal?: (goalSeconds: number) => void
  /** Opens by itself, from an older link to one of the separate forms this replaced. */
  defaultOpen?: boolean
}

/**
 * One door for every change to the plan: a missed run, a short day, travel, feeling unwell, a planned break, an off-track week, a
 * rebuild from today, or an easier or harder plan. Each previews before it saves. Moving a single run stays on that run's day.
 */
export function ChangePlan({ plan, today, units, life, breaks, breakFrom, week, levels, openLevels = false, onReplan, onUseGoal, defaultOpen = false }: Props) {
  const [choice, setChoice] = useState<Choice | null>(breaks && breakFrom ? 'break' : openLevels ? 'level' : null)
  const [message, setMessage] = useState<string | null>(null)
  const levelButton = useRef<HTMLButtonElement>(null)
  const reviewWeek = week?.reviewRemaining && week.applyRemaining ? { reviewRemaining: week.reviewRemaining, applyRemaining: week.applyRemaining } : null
  const rebuild = onReplan && canReplan(plan, today)
  const choices: { value: Choice; label: string }[] = [
    ...(life ? LIFE : []),
    ...(breaks && today < plan.race.date ? [{ value: 'break' as const, label: 'Plan a break' }] : []),
    ...(reviewWeek ? [{ value: 'week' as const, label: 'Week off track' }] : []),
    ...(rebuild ? [{ value: 'rebuild' as const, label: 'Rebuild from today' }] : []),
    ...(levels && today < plan.race.date ? [{ value: 'level' as const, label: 'Make it easier or harder' }] : []),
  ]
  const banner = onReplan && <ReplanBanner plan={plan} onReplan={onReplan} onUseGoal={onUseGoal} />
  if (choices.length === 0) return banner || null
  return (
    <>
      {banner}
      <details className="disclosure change-plan" id="change-plan" open={defaultOpen || !!breakFrom || openLevels || undefined}>
        <summary>Change my plan</summary>
        <p className="field-help">Say what happened, or what you’d like to change. You’ll see what changes before anything is saved.</p>
        <div className="pills" role="group" aria-label="What happened?">
          {choices.map((c) => (
            <button key={c.value} ref={c.value === 'level' ? levelButton : undefined} type="button" className="button button-quiet" aria-pressed={choice === c.value} onClick={() => { setChoice(c.value); setMessage(null) }}>
              {c.label}
            </button>
          ))}
        </div>
        {life && choice && choice !== 'break' && choice !== 'week' && choice !== 'rebuild' && choice !== 'level' && <LifeHappens key={choice} plan={plan} today={today} units={units} actions={life} situation={choice} />}
        {breaks && choice === 'break' && <PlanBreakForm plan={plan} today={today} units={units} actions={breaks} from={breakFrom}
          onDone={() => { setChoice(null); setMessage('Your break is saved. Nothing from it counts as missed.') }} />}
        {/* Here before there's anything to say, so a screen reader hears the words arrive. */}
        {(breaks || levels) && <div role="status">{message && <p className="field-help">{message}</p>}</div>}
        {reviewWeek && choice === 'week' && <RemainingWeekAdjustment current={plan} units={units} actions={reviewWeek} />}
        {onReplan && rebuild && choice === 'rebuild' && <ReplanForm today={today} units={units} onReplan={onReplan} onDone={() => setChoice(null)} />}
        {levels && choice === 'level' && <LevelSwitch plan={plan} units={units} actions={levels} onDone={(text) => { setChoice(null); setMessage(text); levelButton.current?.focus() }} />}
        {breaks && <PlannedBreaks plan={plan} today={today} units={units} actions={breaks} />}
        {life ? <>
          <ChangedDays plan={plan} today={today} units={units} actions={life} />
          <p className="field-help">To move a run, open its day.</p>
        </> : <p className="field-help">Save this plan to change single days.</p>}
      </details>
    </>
  )
}
