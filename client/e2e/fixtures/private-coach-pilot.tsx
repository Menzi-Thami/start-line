import './app-styles'
import { useMemo, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { AuthContext, accountsOff } from '../../src/app/auth-context'
import { PrivateCoachPilotPanel } from '../../src/features/private-coach/PrivateCoachPilotPanel'

/** Actual panel, hook and HTTP client; only identity and API responses are synthetic. Not built into dist. */
export function Fixture() {
  const [other, setOther] = useState(false)
  const auth = useMemo(() => ({ ...accountsOff, enabled: true, sessionReady: true,
    account: { id: other ? 'synthetic-other' : 'synthetic-pilot-owner', name: 'Synthetic runner', email: null },
    getToken: async () => other ? 'synthetic-other' : 'synthetic-pilot-owner',
  }), [other])
  return <AuthContext.Provider value={auth}><main style={{ maxWidth: 1000, margin: '0 auto', padding: 16 }}>
    <h1>Plan</h1><PrivateCoachPilotPanel planId="synthetic-pilot-plan" today="2026-10-18" units="km" controls />
    <button type="button" className="button button-quiet" onClick={() => setOther(true)}>Use another synthetic account</button>
  </main></AuthContext.Provider>
}
createRoot(document.getElementById('root')!).render(<Fixture />)
