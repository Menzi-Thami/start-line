import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import type { PrivateCoachPilot, TrainingPlan } from '../../lib/types'
import { subscribeCheckInCopies } from '../coaching/check-in-storage'

export const PRIVATE_PILOT_CHANGED = 'taperday:private-pilot-changed'
export const PRIVATE_PILOT_REFRESH_MS = 60_000

type State = { kind: 'loading' | 'hidden' } | { kind: 'error'; message: string } | { kind: 'ready'; data: PrivateCoachPilot }

/** No device cache: every outlook belongs to one verified session and one current private plan. */
export function usePrivateCoachPilot(planId: string | null, onBackgroundPlanChanged?: (plan: TrainingPlan) => void) {
  const auth = useAuth()
  const enabled = !!planId && !!auth.account && auth.sessionReady !== false
  const [loaded, setLoaded] = useState<{ owner: typeof auth; planId: string | null; refresh: number; state: State } | null>(null)
  const [refresh, setRefresh] = useState(0)
  const scope = useRef({ auth, planId, enabled })
  useLayoutEffect(() => {
    scope.current = { auth, planId, enabled }
    return () => { scope.current.enabled = false }
  }, [auth, planId, enabled])
  const requests = useRef(new Set<AbortController>())
  const readVersion = useRef(0)
  const mutations = useRef(0)
  const latest = useRef({ loaded, refresh, onBackgroundPlanChanged })
  useLayoutEffect(() => { latest.current = { loaded, refresh, onBackgroundPlanChanged } }, [loaded, refresh, onBackgroundPlanChanged])
  const isCurrent = useCallback(() => scope.current.auth === auth && scope.current.planId === planId && scope.current.enabled, [auth, planId])

  useEffect(() => {
    if (!enabled) return
    let live = true
    const controller = new AbortController()
    const version = ++readVersion.current
    requests.current.add(controller)
    void (async () => {
      try {
        const token = await auth.getToken()
        if (!token) throw new Error('Sign in again to see your training outlook.')
        if (!live || !isCurrent()) return
        const data = await api.me.privateCoachPilot.get(token, controller.signal)
        if (live && isCurrent() && version === readVersion.current) setLoaded({ owner: auth, planId, refresh, state: data.planId === planId ? { kind: 'ready', data } : { kind: 'hidden' } })
      } catch (reason) {
        if (!live || !isCurrent() || controller.signal.aborted || version !== readVersion.current) return
        setLoaded({ owner: auth, planId, refresh, state: reason instanceof ApiError && reason.status === 404 ? { kind: 'hidden' } : { kind: 'error', message: reason instanceof Error ? reason.message : 'Your training outlook could not load.' } })
      } finally { requests.current.delete(controller) }
    })()
    return () => { live = false; controller.abort() }
  }, [enabled, auth, planId, refresh, isCurrent])

  useEffect(() => {
    const active = requests.current
    return () => { active.forEach(controller => controller.abort()); active.clear() }
  }, [auth, planId])

  useEffect(() => {
    const changed = () => setRefresh(value => value + 1)
    window.addEventListener(PRIVATE_PILOT_CHANGED, changed)
    return () => window.removeEventListener(PRIVATE_PILOT_CHANGED, changed)
  }, [])

  useEffect(() => {
    if (!enabled) return
    let busy = false
    const refreshBackground = async () => {
      if (busy || !isCurrent() || mutations.current > 0 || !navigator.onLine || document.visibilityState === 'hidden') return
      const previous = latest.current.loaded
      if (previous?.owner !== auth || previous.planId !== planId || previous.state.kind !== 'ready') return
      busy = true
      const controller = new AbortController()
      const version = ++readVersion.current
      requests.current.add(controller)
      try {
        const token = await auth.getToken()
        if (!token || !isCurrent() || controller.signal.aborted || version !== readVersion.current) return
        const data = await api.me.privateCoachPilot.get(token, controller.signal)
        if (!isCurrent() || controller.signal.aborted || version !== readVersion.current) return
        setLoaded({ owner: auth, planId, refresh: latest.current.refresh,
          state: data.planId === planId ? { kind: 'ready', data } : { kind: 'hidden' } })
        if (data.planId === planId && JSON.stringify(previous.state.data.plan) !== JSON.stringify(data.plan))
          latest.current.onBackgroundPlanChanged?.(data.plan)
      } catch (reason) {
        if (!isCurrent() || controller.signal.aborted || version !== readVersion.current) return
        setLoaded({ owner: auth, planId, refresh: latest.current.refresh,
          state: reason instanceof ApiError && reason.status === 404 ? { kind: 'hidden' }
            : { kind: 'error', message: reason instanceof Error ? reason.message : 'Your training assessment could not refresh.' } })
      } finally { busy = false; requests.current.delete(controller) }
    }
    const changed = () => { void refreshBackground() }
    const unsubscribe = subscribeCheckInCopies(changed)
    const timer = window.setInterval(changed, PRIVATE_PILOT_REFRESH_MS)
    window.addEventListener('focus', changed)
    document.addEventListener('visibilitychange', changed)
    return () => {
      unsubscribe(); window.clearInterval(timer)
      window.removeEventListener('focus', changed)
      document.removeEventListener('visibilitychange', changed)
    }
  }, [enabled, auth, planId, isCurrent])

  const run = useCallback(async <T,>(work: (token: string, signal: AbortSignal) => Promise<T>): Promise<T> => {
    if (!isCurrent()) throw new DOMException('The signed-in runner or plan changed.', 'AbortError')
    const controller = new AbortController()
    readVersion.current++
    mutations.current++
    requests.current.add(controller)
    try {
      const token = await auth.getToken()
      if (!token) throw new Error('Sign in again to update your private coach.')
      if (!isCurrent() || controller.signal.aborted) throw new DOMException('The signed-in runner or plan changed.', 'AbortError')
      const result = await work(token, controller.signal)
      if (!isCurrent() || controller.signal.aborted) throw new DOMException('The signed-in runner or plan changed.', 'AbortError')
      return result
    } finally { mutations.current--; requests.current.delete(controller) }
  }, [auth, isCurrent])

  const replace = (data: PrivateCoachPilot) => {
    if (!isCurrent() || data.planId !== planId) return false
    readVersion.current++
    setLoaded({ owner: auth, planId, refresh: latest.current.refresh, state: { kind: 'ready', data } })
    return true
  }
  const state: State = !enabled ? { kind: 'hidden' } : loaded?.owner === auth && loaded.planId === planId && loaded.refresh === refresh ? loaded.state : { kind: 'loading' }
  return { state, run, replace, retry: () => setRefresh(value => value + 1), isCurrent }
}
