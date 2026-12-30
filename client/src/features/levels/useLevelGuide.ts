import { useEffect, useState } from 'react'
import { api } from '../../lib/api-client'
import type { GeneratePlanRequest, LevelGuide } from '../../lib/types'

/** Long enough that typing a number asks once, short enough to feel like an answer. */
const SETTLE_MS = 500

const LEVEL_COUNT = 3

/** A half-finished answer must never take the form down with it. */
const isGuide = (answer: Partial<LevelGuide> | null): answer is LevelGuide =>
  Array.isArray(answer?.levels) && answer.levels.length === LEVEL_COUNT && answer.levels.every((l) => !!l?.effort && Array.isArray(l.warnings))

/**
 * This runner's plan at each level, for the answers they've given. Kept in memory for as long as the form is open and nowhere
 * else. It's only a help: while it isn't known, or can't be, the choice stands on its own.
 */
export function useLevelGuide(request: GeneratePlanRequest | null): LevelGuide | null {
  // The answer covers every level, so tapping another card must not ask again. The level sent only has to differ from the workouts'.
  const key = request && JSON.stringify({
    ...request, level: request.workouts === 'Medium' ? 'Easy' : 'Medium', levelFrom: null, levelFromKm: null, levelFromLongKm: null,
  } satisfies GeneratePlanRequest)
  const [read, setRead] = useState<{ key: string; guide: LevelGuide } | null>(null)
  useEffect(() => {
    if (!key) return
    const controller = new AbortController()
    const timer = setTimeout(() => {
      api.planLevels(JSON.parse(key) as GeneratePlanRequest, controller.signal)
        .then((guide) => { if (isGuide(guide)) setRead({ key, guide }) })
        .catch(() => undefined)
    }, SETTLE_MS)
    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [key])
  // Never old numbers beside new answers.
  return read && read.key === key ? read.guide : null
}
