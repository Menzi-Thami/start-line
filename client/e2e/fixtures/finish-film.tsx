// Test-only page (served by Vite for Playwright, never in client/dist): the finish film at one size.
// ?km= is the race distance, ?weeks= the block length, ?variant= training or race.
import './app-styles'
import { createRoot } from 'react-dom/client'
import { FinishLineFilm } from '../../src/features/journey/FinishLineFilm'

const params = new URLSearchParams(window.location.search)
const km = params.has('km') ? Number(params.get('km')) : null
const weeks = Number(params.get('weeks') ?? '12')
const variant = params.get('variant') === 'race' ? 'race' : 'training'
const names: Record<string, string> = { '5': 'Green Point 5K', '10': 'Peninsula 10K', '21.1': 'Hoka Half Marathon', '42.2': 'Cape Peninsula Marathon', '56': 'Two Oceans Ultra' }

createRoot(document.getElementById('root')!).render(
  <FinishLineFilm variant={variant} heading={variant === 'race' ? 'RACE FINISHED.' : 'YOU DID IT.'}
    lede={variant === 'race' ? 'You crossed the finish line.' : 'Every planned training run, confirmed.'}
    raceName={names[String(km)] ?? 'Your race'} distanceKm={km} weeks={weeks}
    metrics={[{ value: String(weeks * 4), label: 'Training runs confirmed' }, { value: String(weeks), label: 'Weeks' }]}
    primaryLabel="See my training story" onPrimary={() => undefined} onClose={() => undefined} />,
)
