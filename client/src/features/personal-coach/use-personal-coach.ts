import { useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { PersonalCoach } from '../../lib/types'

/** Loads the coach's review. Null when there is none, or the coach isn't switched on for this runner (404). */
export function usePersonalCoach(): PersonalCoach | null {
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
  return coach
}
