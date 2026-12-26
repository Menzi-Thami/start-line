import { useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { Session } from '../../lib/types'

/**
 * "Download workout (.FIT)" for one upcoming run of the runner's own saved plan. The server builds the file from the
 * saved plan, so it always matches what the plan shows. Downloading never marks the run done. Whether a given watch
 * accepts the file is not promised: how to copy it over sits behind a quiet help disclosure.
 */
export function WorkoutDownload({ planId, session }: { planId: string; session: Session }) {
  const auth = useAuth()
  const [state, setState] = useState<'idle' | 'busy' | 'done'>('idle')
  const [error, setError] = useState('')

  async function download() {
    setError('')
    setState('busy')
    try {
      const token = await auth.getToken()
      if (!token) throw new Error('Sign in again to download this workout.')
      const blob = await api.me.workoutFile(token, planId, session.date, session.type)
      const url = URL.createObjectURL(blob)
      const link = document.createElement('a')
      link.href = url
      link.download = `taperday-${session.date}-${session.type.toLowerCase()}.fit`
      document.body.append(link)
      link.click()
      link.remove()
      window.setTimeout(() => URL.revokeObjectURL(url), 1000)
      setState('done')
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'The download didn’t work. Try again in a moment.')
      setState('idle')
    }
  }

  return <div className="workout-actions">
    <button type="button" className="button button-quiet" onClick={() => void download()} disabled={state === 'busy'} aria-busy={state === 'busy'}>
      {state === 'busy' ? 'Preparing file…' : 'Download workout (.FIT)'}
    </button>
    {state === 'done' && <p className="field-help" role="status">Saved as a .FIT file.</p>}
    {error && <p className="field-help" role="alert">{error}</p>}
    <details className="workout-notes">
      <summary>How to put it on a watch</summary>
      <p>On a Garmin watch, connect it to a computer by USB and copy the file into the watch’s <span className="mono">GARMIN/NewFiles</span> folder. The watch adds it to Training › Workouts when you unplug it.</p>
      <p>Not every watch reads workout files this way, and this hasn’t been checked on every model. The file doesn’t sync over Bluetooth or appear in Garmin Connect by itself.</p>
    </details>
  </div>
}
