import { useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { Units } from '../../lib/format'
import type { CoachingProposal, GoalReview, TrainingPlan } from '../../lib/types'
import { PlanAdjustment, type AdjustmentActions } from '../coaching/PlanAdjustment'
import { TITLES } from '../coaching/verdict-titles'
import { GoalCard } from './GoalCard'
import { mayOfferGoal } from './goal-prompt'

interface Props {
  plan: TrainingPlan
  planId: string
  today: string
  units: Units
  actions: AdjustmentActions
  /** The goal changed: everything showing the plan loads it again. */
  onGoalChanged: () => void
}

// An answer holds for that week or that goal, so Home never asks the same thing twice on this device. Plan still can.
const wasKept = (key: string) => { try { return localStorage.getItem(key) !== null } catch { return false } }
const keep = (key: string) => { try { localStorage.setItem(key, '1') } catch { /* private mode: it may ask again */ } }
const weekKey = (planId: string, week: string) => `taperday.week.kept.${planId}.${week}`
const goalKey = (planId: string, goal: string) => `taperday.goal.kept.${planId}.${goal}`

/** One coaching question at a time: the week's review on Sunday and Monday, otherwise a goal worth changing. */
export function WeeklyCard({ plan, planId, today, units, actions, onGoalChanged }: Props) {
  const { getToken } = useAuth()
  const [week, setWeek] = useState<CoachingProposal | null>(null)
  const [goal, setGoal] = useState<GoalReview | null>(null)
  const [done, setDone] = useState(false)
  const reviewDay = new Date(today).getUTCDay() <= 1
  const checkGoal = mayOfferGoal(plan, today)
  useEffect(() => {
    if (plan.isPrivate || (!reviewDay && !checkGoal)) return
    let active = true
    void (async () => {
      try {
        const token = await getToken()
        if (!active || !token) return
        if (reviewDay) {
          const result = await api.me.reviewCoaching(token, planId)
          if (!active) return
          if (result.canApply && !result.unsupportedReason && result.review && !wasKept(weekKey(planId, result.review.targetWeek))) { setWeek(result); return }
        }
        if (!checkGoal) return
        const review = await api.me.reviewGoal(token, planId)
        if (active && review.suggestedGoal && !wasKept(goalKey(planId, review.suggestedGoal))) setGoal(review)
      } catch {
        // A failed background preview must not block today's workout. Plan still offers a manual review.
      }
    })()
    return () => { active = false }
  }, [reviewDay, checkGoal, getToken, planId, plan.isPrivate])
  if (done || plan.isPrivate) return null
  const target = week?.review?.targetWeek
  const note = week?.proposed.coaching?.find(c => c.weekStart === target)
  if (note && week && target) return (
    <details className="callout">
      <summary>{TITLES[note.verdict]} · Review week</summary>
      <PlanAdjustment key={week.token} current={plan} units={units} initial={week} actions={{
        ...actions,
        apply: async (token, recovery) => { await actions.apply(token, recovery); setDone(true) },
        decline: async (token, recovery) => { await actions.decline?.(token, recovery); keep(weekKey(planId, target)); setDone(true) },
      }} />
    </details>
  )
  if (!goal?.suggestedGoal) return null
  return <GoalCard review={goal} today={today} units={units}
    onKeep={() => { keep(goalKey(planId, goal.suggestedGoal!)); setDone(true) }}
    onAccept={async token => {
      const auth = await getToken()
      if (!auth) throw new Error('Sign in again to update your goal.')
      await api.me.applyGoal(auth, planId, token)
      setDone(true)
      onGoalChanged()
    }} />
}
