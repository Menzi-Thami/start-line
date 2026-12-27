import { useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import { goalPrompt } from './goal-prompt'
import type { Units } from '../../lib/format'
import type { CoachingProposal, TrainingPlan } from '../../lib/types'
import { PlanAdjustment, type AdjustmentActions } from '../coaching/PlanAdjustment'
import { TITLES } from '../coaching/verdict-titles'

interface Props {
  plan: TrainingPlan
  planId: string
  today: string
  units: Units
  actions: AdjustmentActions
  openPlan: () => void
}

export function WeeklyCard({ plan, planId, today, units, actions, openPlan }: Props) {
  const { getToken } = useAuth()
  const [preview, setPreview] = useState<CoachingProposal | null>(null)
  const [dismissed, setDismissed] = useState(false)
  const day = new Date(today).getUTCDay()
  useEffect(() => {
    if (day > 1 || plan.isPrivate) return
    let active = true
    void (async () => {
      try {
        const token = await getToken()
        if (!active || !token) return
        const result = await api.me.reviewCoaching(token, planId)
        if (active && result.canApply && !result.unsupportedReason && result.review) setPreview(result)
      } catch {
        // A failed background preview must not block today's workout. Plan still offers a manual review.
      }
    })()
    return () => { active = false }
  }, [day, getToken, planId, plan.isPrivate])
  if (dismissed || plan.isPrivate) return null
  const note = preview?.proposed.coaching?.find(c => c.weekStart === preview.review?.targetWeek)
  const goal = goalPrompt(plan, today)
  if (note && preview) return (
    <details className="callout">
      <summary>{TITLES[note.verdict]} · Review week</summary>
      <PlanAdjustment key={preview.token} current={plan} units={units} initial={preview} actions={{
        ...actions,
        apply: async (token, recovery) => { await actions.apply(token, recovery); setDismissed(true) },
        decline: async (token, recovery) => { await actions.decline?.(token, recovery); setDismissed(true) },
      }} />
    </details>
  )
  if (!goal) return null
  return (
    <section className="callout" aria-label="Race goal review">
      <strong>{goal.faster ? 'A faster goal may be within reach' : 'A steadier target may fit better'}</strong>
      <p>{goal.label} · Your goal stays yours to choose.</p>
      <button type="button" className="button" onClick={openPlan}>Review in Plan</button>
      <button type="button" className="button button-quiet" onClick={() => setDismissed(true)}>Keep my goal</button>
    </section>
  )
}
