import { useCallback, useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { RunAnalysis } from '../../lib/types'

/** The run's analysis. Extra to the recording: until it arrives, or without it, the page shows what was recorded. */
export function useRunAnalysis(id: string): { analysis: RunAnalysis | null; reload: () => void } {
  const auth = useAuth()
  const [loaded, setLoaded] = useState<RunAnalysis | null>(null)
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    const controller = new AbortController()
    void auth.getToken()
      .then(token => (token ? api.me.runAnalysis(token, id, controller.signal) : null))
      .then(result => { if (!controller.signal.aborted && result?.activityId === id) setLoaded(result) })
      .catch(() => undefined)
    return () => controller.abort()
  }, [auth, id, attempt])

  return { analysis: loaded?.activityId === id ? loaded : null, reload: useCallback(() => setAttempt(n => n + 1), []) }
}
