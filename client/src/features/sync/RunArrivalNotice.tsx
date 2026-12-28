import { useEffect } from 'react'
import type { ActivitySummary } from '../../lib/types'

export function RunArrivalNotice({ run, onOpen, dismiss }: {
  run: ActivitySummary
  onOpen: (id: string) => void
  dismiss: () => void
}) {
  useEffect(() => {
    let timer: number | undefined
    const schedule = () => {
      window.clearTimeout(timer)
      if (document.visibilityState === 'visible') timer = window.setTimeout(dismiss, 12000)
    }
    schedule()
    document.addEventListener('visibilitychange', schedule)
    return () => {
      window.clearTimeout(timer)
      document.removeEventListener('visibilitychange', schedule)
    }
  }, [run.id, dismiss])

  return <aside className="panel" aria-label="New run" style={{
    position: 'fixed', insetInline: '1rem', top: 'calc(env(safe-area-inset-top, 0px) + 1rem)',
    zIndex: 60, maxWidth: '28rem', marginInline: 'auto', background: 'var(--surface)',
    border: '1px solid var(--line)', boxShadow: '0 8px 30px #0003', padding: '1rem',
  }}>
    <strong role="status">Your Strava run is ready.</strong>
    <div style={{ display: 'flex', gap: '1rem', justifyContent: 'space-between' }}>
      <button type="button" className="link-button" onClick={() => { dismiss(); onOpen(run.id) }}>View run</button>
      <button type="button" className="link-button" onClick={dismiss}>Dismiss</button>
    </div>
  </aside>
}
