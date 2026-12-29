import { useCallback, useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { RunAnalysis } from '../../lib/types'

/** The run's analysis. Extra to the recording: until it arrives, or without it, the page shows what was recorded. */
export function useRunAnalysis(id: string): { analysis: RunAnalysis | null; failed: boolean; reload: () => void } {
  const auth = useAuth()
  const [loaded, setLoaded] = useState<RunAnalysis | null>(null)
  const [failed, setFailed] = useState(false)
  const [attempt, setAttempt] = useState(0)

  useEffect(() => {
    const controller = new AbortController()
    void auth.getToken()
      .then(token => (token ? api.me.runAnalysis(token, id, controller.signal) : Promise.reject(new Error('Signed out'))))
      .then(result => {
        if (controller.signal.aborted) return
        if (result?.activityId !== id) throw new Error('Not this run’s analysis')
        setLoaded(result)
        setFailed(false)
      })
      .catch(() => { if (!controller.signal.aborted) setFailed(true) })
    return () => controller.abort()
  }, [auth, id, attempt])

  return { analysis: loaded?.activityId === id ? loaded : null, failed, reload: useCallback(() => { setFailed(false); setAttempt(n => n + 1) }, []) }
}
