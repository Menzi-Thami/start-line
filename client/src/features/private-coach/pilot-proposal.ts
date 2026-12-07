/**
 * An assistant's preview comes with a review link: `/?view=home#pilot-proposal=<proof>`. Browsers never send the fragment
 * to a server, so the proof stays out of request logs. It is kept for this tab only, for as long as the proof itself is
 * valid, and opening it is never approval: the owner still reviews the change and chooses Apply.
 */
const KEY = 'taperday:pilot-proposal'
const PREFIX = '#pilot-proposal='
const LIFETIME_MS = 15 * 60 * 1000
const MAX_LENGTH = 16384

export function capturePilotProposal(): void {
  if (!window.location.hash.startsWith(PREFIX)) return
  let proposal = ''
  try { proposal = decodeURIComponent(window.location.hash.slice(PREFIX.length)) } catch { proposal = '' }
  window.history.replaceState(window.history.state, '', `${window.location.pathname}${window.location.search}`)
  if (!proposal || proposal.length > MAX_LENGTH) return
  try { window.sessionStorage.setItem(KEY, JSON.stringify({ proposal, at: Date.now() })) } catch { /* Private browsing without storage: the link can be opened again. */ }
}

export function pendingPilotProposal(): string | null {
  try {
    const stored = window.sessionStorage.getItem(KEY)
    if (!stored) return null
    const { proposal, at } = JSON.parse(stored) as { proposal?: unknown; at?: unknown }
    if (typeof proposal === 'string' && typeof at === 'number' && Date.now() - at < LIFETIME_MS) return proposal
    window.sessionStorage.removeItem(KEY)
  } catch { /* Unreadable storage holds no proposal. */ }
  return null
}

export function clearPilotProposal(): void {
  try { window.sessionStorage.removeItem(KEY) } catch { /* Nothing stored. */ }
}
