import { useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import { formatDistance, type Units } from '../../lib/format'
import { count } from '../../lib/plural'
import type { PerformanceOutlook } from '../../lib/types'
import { PoweredByStrava } from '../sync/StravaBrand'
import { TrainingOutlookBanner } from './TrainingOutlookBanner'

/**
 * Every runner's outlook on Home: what their own recordings point to, with nothing marked as a race. Asked for again when
 * runs or check-ins change and when the first synced run behind it lapses; nothing is kept on the device.
 */
export function PerformanceOutlookCard({ planId, refreshKey, units, today, marathonDate, onApplied }: { marathonDate?: string; today?: string; onApplied?: () => void; planId: string; refreshKey: string; units: Units }) {
  const auth = useAuth()
  const [data, setData] = useState<PerformanceOutlook | null>(null)
  const [refresh, setRefresh] = useState(0)

  useEffect(() => {
    let cancelled = false
    auth.getToken()
      .then((token) => (token ? api.me.outlook(token, planId) : null))
      .then((next) => { if (!cancelled) setData(next) })
      // Without an answer the card stays away: Home never shows a time it can't stand behind.
      .catch(() => { if (!cancelled) setData(null) })
    return () => { cancelled = true }
  }, [auth, planId, refreshKey, refresh])

  useEffect(() => {
    const left = data?.expiresAt ? Date.parse(data.expiresAt) - Date.now() : NaN
    if (!Number.isFinite(left)) return
    const timer = window.setTimeout(() => { setData(null); setRefresh((n) => n + 1) }, Math.min(Math.max(left, 0) + 1000, 2_147_483_647))
    return () => window.clearTimeout(timer)
  }, [data])

  if (!data?.outlook) return null
  return <>
    <TrainingOutlookBanner standard={today ? { today, marathonDate, units, applied: () => { setData(null); setRefresh(n => n + 1); onApplied?.() } } : undefined} planId={planId} raceAim={data.raceAim} raceAimVerdict={data.raceAimVerdict} suggestedSeconds={data.suggestedFinishSeconds} outlook={data.outlook} />
    {data.runs > 0 && <p className="field-help">
      From {count(data.runs, 'recent run')} · Longest {formatDistance(data.longestRunKm, units)}{data.typicalWeeklyKm ? ` · Typical week ${formatDistance(data.typicalWeeklyKm, units)}` : ''}
    </p>}
    {data.stravaRuns > 0 && <PoweredByStrava />}
  </>
}
