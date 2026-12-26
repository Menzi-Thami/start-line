import { useCallback, useEffect, useState } from 'react'
import { useAuth } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import { formatDate } from '../../lib/format'
import type { CoachCheck, CoachStatus } from '../../lib/types'

const OUTCOME: Record<string, string> = {
  ok: 'Working',
  provider_used: 'The AI designed the week, checked by the training rules',
  rules_only: 'Training rules only (the AI wasn’t asked)',
  provider_hold: 'The AI held the week as written',
  provider_invalid: 'The AI’s suggestion broke a training rule, so the rules were used',
  consent_revoked: 'Assistant consent was withdrawn during the review',
  not_configured: 'Not configured',
  no_credit: 'The AI account has no credit left. Add credit with the provider, or use a free provider',
  payment_required: 'Google says this key’s project needs payment, so the free tier isn’t being used. Make the key in a project without billing',
  key_refused: 'The key was refused. Make a new one and store it again',
  verification_required: 'Google asks you to verify your account in AI Studio before the free tier works',
  model_unavailable: 'The AI model isn’t available to your account',
  rejected: 'The AI provider rejected the request',
  outage: 'The provider didn’t respond (an outage on their side). Try again later',
  timeout: 'Timed out. Try again later',
  rate_limited: 'Too many requests. Try again in a minute',
  unavailable: 'The provider couldn’t be reached',
  refused: 'The AI declined to answer',
  malformed: 'The AI’s answer couldn’t be read',
}

const describe = (code: string | null | undefined) => code ? OUTCOME[code] ?? code : 'No review yet'

function Row({ label, on, detail }: { label: string; on: boolean; detail?: string }) {
  return <li><strong>{on ? 'On' : 'Off'}</strong> · {label}{detail ? ` (${detail})` : ''}</li>
}

/** Owner-only: what's switched on, how the last review went, and live checks of the AI and Garmin. Shows nothing for anyone else. */
export function CoachStatusPanel() {
  const auth = useAuth()
  const [status, setStatus] = useState<CoachStatus | null>(null)
  const [checks, setChecks] = useState<Partial<Record<'ai' | 'garmin', CoachCheck>>>({})
  const [busy, setBusy] = useState<'ai' | 'garmin' | null>(null)
  const [failed, setFailed] = useState<string | null>(null)
  useEffect(() => {
    let live = true
    void (async () => {
      try {
        const token = await auth.getToken()
        if (!token) return
        const result = await api.me.coachStatus(token)
        if (live) setStatus(result)
      } catch {
        // Not the coach's owner (404) or not reachable: show nothing.
      }
    })()
    return () => { live = false }
  }, [auth])
  const check = useCallback(async (which: 'ai' | 'garmin') => {
    setBusy(which); setFailed(null)
    try {
      const token = await auth.getToken()
      if (!token) throw new Error('Sign in again to run the check.')
      const result = await api.me.checkCoach(token, which)
      setChecks(current => ({ ...current, [which]: result }))
    } catch (reason) {
      setFailed(reason instanceof ApiError ? reason.message : 'The check didn’t run. Try again in a moment.')
    } finally { setBusy(null) }
  }, [auth])
  if (!status) return null
  return (
    <details className="panel home-card coach-status">
      <summary>Coach status{status.aiWillRun ? ' · AI on' : ''}</summary>
      <ul>
        <Row label="Weekly coach" on={status.coachOn} />
        <Row label="Coordinated weekly plans" on={status.weeklyEngineOn} />
        <Row label="Garmin connection" on={status.garminConfigured} />
        <Row label="AI provider" on={status.aiConfigured} detail={status.aiModel ?? undefined} />
        <Row label="Private coach pilot" on={status.pilotOn} />
        <Row label="Assistant consent (Plan → Private coach controls)" on={status.assistantConsent} />
      </ul>
      <p>{status.aiWillRun ? 'The AI will design your next weekly review, checked by the training rules.' : 'The next weekly review uses the training rules only.'}</p>
      <p className="field-help">
        Last review: {status.lastReviewWeek ? `week of ${formatDate(status.lastReviewWeek, 'dayMonth')} · ${describe(status.lastOutcome)}` : 'none yet'}.
        {' '}Last AI-designed week: {status.lastAiReviewWeek ? formatDate(status.lastAiReviewWeek, 'dayMonth') : 'none yet'}.
      </p>
      <div className="submit-row">
        <button type="button" className="button button-quiet" disabled={busy !== null} aria-busy={busy === 'ai'} onClick={() => void check('ai')}>{busy === 'ai' ? 'Checking…' : 'Check AI now'}</button>
        <button type="button" className="button button-quiet" disabled={busy !== null} aria-busy={busy === 'garmin'} onClick={() => void check('garmin')}>{busy === 'garmin' ? 'Checking…' : 'Check Garmin now'}</button>
      </div>
      {checks.ai && <p role="status">AI{status.aiModel ? ` (${status.aiModel.split(',')[0]})` : ''}: {describe(checks.ai.outcome)}.</p>}
      {checks.garmin && <p role="status">Garmin: {describe(checks.garmin.outcome)}{checks.garmin.runs != null ? `, ${checks.garmin.runs} runs in the last week` : ''}.</p>}
      {failed && <p role="alert">{failed}</p>}
      <p className="field-help">The AI check sends one made-up week with none of your data. Nothing is saved.</p>
    </details>
  )
}
