import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import type { PrivateCoachPilot } from '../../lib/types'

export const PRIVATE_PILOT_CHANGED = 'taperday:private-pilot-changed'

type State = { kind: 'loading' | 'hidden' } | { kind: 'error'; message: string } | { kind: 'ready'; data: PrivateCoachPilot }

function responseState(data: PrivateCoachPilot, planId: string | null): State {
  if (data.planId !== planId) return { kind: 'hidden' }
  const until = data.importedTraining?.expiresAt
  if (until && Date.parse(until) <= Date.now()) return { kind: 'error', message: 'The recorded evidence has expired. Refresh the outlook to review current sources.' }
  return { kind: 'ready', data }
}

/** Memory only: imported evidence belongs to one owner, source snapshot and current private plan. */
export function usePrivateCoachPilot(planId: string | null, evidenceKey = '') {
  const auth = useAuth()
  const enabled = !!planId && !!auth.account && auth.sessionReady !== false
  const [loaded, setLoaded] = useState<{ owner: typeof auth; planId: string | null; evidenceKey: string; state: State } | null>(null)
  const [refresh, setRefresh] = useState(0)
  const [clock, setClock] = useState(Date.now)
  const generation = useRef(0)
  const scope = useRef({ auth, planId, evidenceKey, enabled })
  useLayoutEffect(() => {
    scope.current = { auth, planId, evidenceKey, enabled }
    return () => { scope.current.enabled = false }
  }, [auth, planId, evidenceKey, enabled])
  const requests = useRef(new Set<AbortController>())
  const isCurrent = useCallback(() => scope.current.auth === auth && scope.current.planId === planId && scope.current.evidenceKey === evidenceKey && scope.current.enabled, [auth, planId, evidenceKey])

  useEffect(() => {
    if (!enabled) return
    let live = true
    const version = generation.current
    const controller = new AbortController()
    requests.current.add(controller)
    void (async () => {
      try {
        const token = await auth.getToken()
        if (!token) throw new Error('Sign in again to see your training outlook.')
        if (!live || !isCurrent()) return
        const data = await api.me.privateCoachPilot.get(token, controller.signal)
        if (live && isCurrent() && generation.current === version) setLoaded({ owner: auth, planId, evidenceKey, state: responseState(data, planId) })
      } catch (reason) {
        if (!live || !isCurrent() || controller.signal.aborted || generation.current !== version) return
        setLoaded({ owner: auth, planId, evidenceKey, state: reason instanceof ApiError && reason.status === 404 ? { kind: 'hidden' } : { kind: 'error', message: reason instanceof Error ? reason.message : 'Your training outlook could not load.' } })
      } finally { requests.current.delete(controller) }
    })()
    return () => { live = false; controller.abort() }
  }, [enabled, auth, planId, evidenceKey, refresh, isCurrent])

  useEffect(() => {
    const active = requests.current
    return () => { active.forEach(controller => controller.abort()); active.clear() }
  }, [auth, planId, evidenceKey])

  useEffect(() => {
    if (!enabled) return
    const refreshVisible = () => {
      if (document.visibilityState === 'hidden') return
      setClock(Date.now()); setRefresh(value => value + 1)
    }
    const changed = () => { generation.current++; setLoaded(null); refreshVisible() }
    window.addEventListener(PRIVATE_PILOT_CHANGED, changed)
    window.addEventListener('focus', refreshVisible)
    document.addEventListener('visibilitychange', refreshVisible)
    const timer = window.setInterval(refreshVisible, 60_000)
    return () => {
      window.clearInterval(timer)
      window.removeEventListener(PRIVATE_PILOT_CHANGED, changed)
      window.removeEventListener('focus', refreshVisible)
      document.removeEventListener('visibilitychange', refreshVisible)
    }
  }, [enabled])

  const scoped = loaded?.owner === auth && loaded.planId === planId && loaded.evidenceKey === evidenceKey ? loaded.state : null
  const expires = scoped?.kind === 'ready' ? scoped.data.importedTraining?.expiresAt : null
  const expiresAt = expires ? Date.parse(expires) : null
  useEffect(() => {
    if (expiresAt == null || !Number.isFinite(expiresAt)) return
    const timer = window.setTimeout(() => {
      // Hide the old projection immediately, including when the refresh fails or the tab was backgrounded.
      setClock(Date.now()); setLoaded(null); setRefresh(value => value + 1)
    }, Math.max(0, Math.min(expiresAt - Date.now(), 2_147_483_647)))
    return () => window.clearTimeout(timer)
  }, [expiresAt])

  const run = useCallback(async <T,>(work: (token: string, signal: AbortSignal) => Promise<T>): Promise<T> => {
    if (!isCurrent()) throw new DOMException('The signed-in runner or plan changed.', 'AbortError')
    generation.current++
    const controller = new AbortController()
    requests.current.add(controller)
    try {
      const token = await auth.getToken()
      if (!token) throw new Error('Sign in again to update your private coach.')
      if (!isCurrent() || controller.signal.aborted) throw new DOMException('The signed-in runner or plan changed.', 'AbortError')
      const result = await work(token, controller.signal)
      if (!isCurrent() || controller.signal.aborted) throw new DOMException('The signed-in runner or plan changed.', 'AbortError')
      generation.current++
      return result
    } finally { requests.current.delete(controller) }
  }, [auth, isCurrent])

  const replace = (data: PrivateCoachPilot) => {
    if (!isCurrent() || data.planId !== planId) return false
    generation.current++
    setLoaded({ owner: auth, planId, evidenceKey, state: responseState(data, planId) })
    return true
  }
  const expired = expiresAt != null && expiresAt <= clock
  const state: State = !enabled ? { kind: 'hidden' } : scoped && !expired ? scoped : { kind: 'loading' }
  return { state, run, replace, retry: () => { setLoaded(null); setRefresh(value => value + 1) }, isCurrent }
}
