import { lazy, Suspense, useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { PreparedPlan } from '../../lib/types'
import { Runner } from '../shared/Runner'
import './waiting-plan.css'

const load = () => import('./PlanWalkthrough')
const PlanWalkthrough = lazy(() => load().then(module => ({ default: module.PlanWalkthrough })))

/**
 * "Your new plan is waiting": on Home until the runner accepts it. In Account the same walkthrough can be watched again,
 * also after they have. Nothing about the plan is kept on the device.
 */
export function WaitingPlan({ again = false }: { again?: boolean }) {
  const auth = useAuth()
  const [prepared, setPrepared] = useState<PreparedPlan | null>(null)
  const [open, setOpen] = useState(false)
  useEffect(() => {
    const request = new AbortController()
    // Nothing to show is the normal answer, and a failed check is no reason to interrupt Home: it asks again next time.
    auth.getToken().then(token => token ? api.me.preparedPlan(token, request.signal) : null)
      .then(found => {
        if (request.signal.aborted) return
        setPrepared(found ?? null)
        // Fetched as soon as there's something to show, so "Show me" opens at once.
        return found ? load().then(() => undefined) : undefined
      }).catch(() => undefined)
    return () => request.abort()
  }, [auth])
  if (!prepared || prepared.accepted && !again && !open) return null
  return <>
    {again ? <button type="button" className="button" onClick={() => setOpen(true)}>{prepared.accepted ? 'Watch how to run your plan' : 'See the plan waiting for you'}</button>
      : !prepared.accepted && <section className="waiting-plan" aria-label="Your new plan">
        <span className="waiting-plan-runner"><Runner pose="victory" size={52} /></span>
        <p>{prepared.greeting}</p>
        <button type="button" className="button button-primary" onClick={() => setOpen(true)}>Show me</button>
      </section>}
    {open && <Suspense fallback={null}><PlanWalkthrough prepared={prepared} onClose={() => setOpen(false)} onAccepted={() => setPrepared({ ...prepared, accepted: true })} /></Suspense>}
  </>
}
