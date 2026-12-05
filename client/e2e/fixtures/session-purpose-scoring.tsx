import './app-styles'
import { useMemo, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { accountsOff, AuthContext } from '../../src/app/auth-context'
import { ActivityPage } from '../../src/features/activities/ActivityPage'

// Local Playwright entry only. Every identity and API response is synthetic; this entry is not built for production.
export function Fixture() {
  const [otherAccount, setOtherAccount] = useState(false)
  const auth = useMemo(() => {
    const id = otherAccount ? 'synthetic-other-owner' : 'synthetic-scoring-owner'
    return { ...accountsOff, enabled: true, sessionReady: true, account: { id, name: 'Scoring QA', email: null }, getToken: () => Promise.resolve(id) }
  }, [otherAccount])
  const units = new URLSearchParams(location.search).get('units') === 'mi' ? 'mi' : 'km'
  return <AuthContext.Provider value={auth}>
    <main style={{ maxWidth: 1200, margin: '0 auto', padding: 16 }}>
      <button type="button" className="button button-quiet" onClick={() => setOtherAccount(true)}>Use another synthetic account</button>
      <ActivityPage id="synthetic-assessed-run" units={units} onBack={() => undefined} onDeleted={() => undefined} />
    </main>
  </AuthContext.Provider>
}

createRoot(document.getElementById('root')!).render(<Fixture />)
