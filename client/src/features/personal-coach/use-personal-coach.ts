import { useCallback, useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { PersonalCoach } from '../../lib/types'

/**
 * Loads the coach's review. `coach` is null when there is none, or the coach isn't switched on for this runner (404).
 * `answer` accepts or declines the review's suggestion and shows the coach as the server returns it.
 */
export function usePersonalCoach(onPlanChanged?: () => void, refresh?: string): {
  coach: PersonalCoach | null
  answer: (weekStart: string, accept: boolean) => Promise<void>
  undo: (weekStart: string) => Promise<void>
} {
  const auth = useAuth()
  const [coach, setCoach] = useState<PersonalCoach | null>(null)
  useEffect(() => {
    let live = true
    void (async () => {
      try {
        const token = await auth.getToken()
        if (!token) return
        const result = await api.me.personalCoach?.(token)
        if (!result) return
        if (live) setCoach(result)
      } catch {
        // Not switched on for this runner (404), not reachable, or anything else: Home simply has no coach card.
      }
    })()
    return () => { live = false }
    // A new or changed check-in (refresh) reloads the coach: its after-run feedback and any recommendation it withdraws.
  }, [auth, refresh])
  const answer = useCallback(async (weekStart: string, accept: boolean) => {
    const token = await auth.getToken()
    if (!token) throw new Error('Sign in again to answer your coach.')
    setCoach(await api.me.answerCoachSuggestion(token, weekStart, accept))
    // Accepting changes the plan: reload it so Plan, Home and the week's steps agree with the coach.
    if (accept) onPlanChanged?.()
  }, [auth, onPlanChanged])
  const undo = useCallback(async (weekStart: string) => {
    const token = await auth.getToken()
    if (!token) throw new Error('Sign in again to change your plan.')
    setCoach(await api.me.undoCoachChange(token, weekStart))
    onPlanChanged?.()
  }, [auth, onPlanChanged])
  return { coach, answer, undo }
}
