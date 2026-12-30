import './app-styles'
import { useState } from 'react'
import { createRoot } from 'react-dom/client'
import { ChangePlan } from '../../src/features/plan/ChangePlan'
import type { LevelActions } from '../../src/features/levels/LevelSwitch'
import { planWords } from '../../src/features/levels/level-words'
import type { LevelRequest, TrainingPlan } from '../../src/lib/types'
import plan from '../../src/test/fixtures/plan-5k.json'
import { easierPreview, mediumPlan } from '../../src/test/level-fixtures'

// Served only by Playwright's local Vite server: the real screens with a synthetic plan API.
const fixture = plan as unknown as TrainingPlan
const beforeLevels = new URLSearchParams(window.location.search).has('older')

export function TrainingLevels() {
  const [now, setNow] = useState<LevelRequest>({ level: 'Medium', workouts: null })
  const actions: LevelActions = {
    get: async () => beforeLevels ? { ...mediumPlan, level: null } : { ...mediumPlan, ...now, suggested: 'Hard', reason: 'You already run about 60 km a week, so you have the base for it.' },
    preview: async (change) => ({ ...easierPreview, ...change }),
    apply: async (change) => setNow(change),
    reload: async () => ({ level: now.level, workouts: now.workouts ?? null }),
  }
  return (
    <main className="page">
      <h1>Your training</h1>
      <h2>Your plan</h2>
      <ul className="plan-facts"><li>{planWords(now.level, now.workouts)}</li></ul>
      <ChangePlan plan={fixture} today="2026-10-22" units="km" levels={actions} />
    </main>
  )
}
createRoot(document.getElementById('root')!).render(<TrainingLevels />)
