import './app-styles'
import { useMemo, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { AuthContext, accountsOff } from '../../src/app/auth-context'
import { PrivateCoachPilotPanel } from '../../src/features/private-coach/PrivateCoachPilotPanel'
import { PostRunRating } from '../../src/features/coaching/PostRunRating'
import { useCheckIns } from '../../src/features/coaching/useCheckIns'
import type { Session } from '../../src/lib/types'

const interval: Session = { date: '2026-10-17', type: 'Intervals', title: 'Controlled interval workout', detail: 'Synthetic measured work reps.',
  purpose: 'Controlled quality', distanceKm: 8, zone: 'Interval', exercises: [], prescriptionId: 'synthetic-quality', targetRpe: 7,
  steps: [{ kind: 'Run', distanceKm: 1, durationSeconds: null, zone: 'Interval', fastestSecondsPerKm: 300,
    slowestSecondsPerKm: 310, effort: 'Controlled', times: 1, steps: [] }] }

function PrivateWorkoutFeedback() {
  const checkIns = useCheckIns('synthetic-pilot-plan')
  return checkIns.ready ? <section className="panel" aria-label="Private workout feedback">
    <h2>{interval.title}</h2><PostRunRating session={interval} coach={{ ...checkIns, today: '2026-10-18', units: 'km' }} />
  </section> : <p>Loading workout feedback…</p>
}

/** Actual panel, hook and HTTP client; only identity and API responses are synthetic. Not built into dist. */
export function Fixture() {
  const [other, setOther] = useState(false)
  const auth = useMemo(() => ({ ...accountsOff, enabled: true, sessionReady: true,
    account: { id: other ? 'synthetic-other' : 'synthetic-pilot-owner', name: 'Synthetic runner', email: null },
    getToken: async () => other ? 'synthetic-other' : 'synthetic-pilot-owner',
  }), [other])
  return <AuthContext.Provider value={auth}><main style={{ maxWidth: 1000, margin: '0 auto', padding: 16 }}>
    <h1>Plan</h1><PrivateCoachPilotPanel planId="synthetic-pilot-plan" today="2026-10-18" units="km" controls />
    {!other && <PrivateWorkoutFeedback />}
    <button type="button" className="button button-quiet" onClick={() => setOther(true)}>Use another synthetic account</button>
  </main></AuthContext.Provider>
}
createRoot(document.getElementById('root')!).render(<Fixture />)
