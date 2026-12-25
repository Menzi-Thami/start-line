import './app-styles'
import { useMemo } from 'react'
import { createRoot } from 'react-dom/client'
import { AuthContext, accountsOff } from '../../src/app/auth-context'
import { PersonalCoachCard } from '../../src/features/personal-coach/PersonalCoachCard'
import { usePersonalCoach } from '../../src/features/personal-coach/use-personal-coach'

/** The actual Home coach card, hook and HTTP client; only identity and API responses are synthetic. Not built into dist. */
function Coach() {
  const { coach, answer, undo } = usePersonalCoach(() => { document.body.dataset.planReloads = String(Number(document.body.dataset.planReloads ?? 0) + 1) })
  return coach ? <PersonalCoachCard coach={coach} units="km" onAnswer={answer} onUndo={undo} /> : <p>Loading…</p>
}

export function Fixture() {
  const auth = useMemo(() => ({ ...accountsOff, enabled: true, sessionReady: true,
    account: { id: 'synthetic-coach-owner', name: 'Synthetic runner', email: null },
    getToken: async () => 'synthetic-coach-owner',
  }), [])
  return <AuthContext.Provider value={auth}><main style={{ maxWidth: 720, margin: '0 auto', padding: 16 }}>
    <h1>Home</h1><Coach />
  </main></AuthContext.Provider>
}
createRoot(document.getElementById('root')!).render(<Fixture />)
