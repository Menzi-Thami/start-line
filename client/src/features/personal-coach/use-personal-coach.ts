import { useCallback, useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { PersonalCoach } from '../../lib/types'

/**
 * Loads the coach's review. `coach` is null when there is none, or the coach isn't switched on for this runner (404).
 * `answer` accepts or declines the review's suggestion and shows the coach as the server returns it.
 */
export function usePersonalCoach(): { coach: PersonalCoach | null; answer: (weekStart: string, accept: boolean) => Promise<void> } {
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
  }, [auth])
  const answer = useCallback(async (weekStart: string, accept: boolean) => {
    const token = await auth.getToken()
    if (!token) throw new Error('Sign in again to answer your coach.')
    setCoach(await api.me.answerCoachSuggestion(token, weekStart, accept))
  }, [auth])
  return { coach, answer }
}
