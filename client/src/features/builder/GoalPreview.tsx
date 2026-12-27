import { useEffect, useState } from 'react'
import { api } from '../../lib/api-client'
import type { GeneratePlanRequest, GoalOutlook } from '../../lib/types'
import { OutlookCard } from '../plan/OutlookCard'

/** Long enough that typing a number asks once, short enough to feel like an answer. */
const SETTLE_MS = 500

/** A half-finished answer must never take the form down with it. */
const isOutlook = (answer: Partial<GoalOutlook> | null) => !!answer?.verdict && !!answer.summary && Array.isArray(answer.reasons)

/**
 * How big an ask the goal is, before the plan is built. It's only advice: any goal can be built, so when it can't be
 * worked out the step carries on without it.
 */
export function GoalPreview({ request, onUseGoal, onAddResult }: { request: GeneratePlanRequest; onUseGoal: (seconds: number) => void; onAddResult: () => void }) {
  const key = JSON.stringify(request)
  const [read, setRead] = useState<{ key: string; outlook: GoalOutlook } | null>(null)
  useEffect(() => {
    const controller = new AbortController()
    const timer = setTimeout(() => {
      api.checkGoal(JSON.parse(key) as GeneratePlanRequest, controller.signal)
        .then((outlook) => { if (isOutlook(outlook)) setRead({ key, outlook }) })
        .catch(() => undefined)
    }, SETTLE_MS)
    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [key])
  // Never an old answer beside a new goal.
  return <div aria-live="polite">{read?.key === key && <OutlookCard outlook={read.outlook} onUseGoal={onUseGoal} onAddResult={onAddResult} />}</div>
}
