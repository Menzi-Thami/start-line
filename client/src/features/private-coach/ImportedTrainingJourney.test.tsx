import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, expect, it, vi } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import { privateCoachFixture, privateTrainingFixture } from '../../test/private-coach-fixture'
import { PrivateCoachPilotPanel } from './PrivateCoachPilotPanel'

const auth = { ...accountsOff, enabled: true, sessionReady: true,
  account: { id: 'synthetic-pilot-owner', name: 'Synthetic runner', email: null }, getToken: async () => 'synthetic-token' }
afterEach(() => { vi.restoreAllMocks(); vi.useRealTimers() })

it('reviews existing recordings without retyping metrics and persists only owner judgement through failure, retry and reload', async () => {
  const user = userEvent.setup()
  const data = { ...privateCoachFixture(), benchmarks: [], importedTraining: privateTrainingFixture() }
  data.outlook = { ...data.outlook, status: 'InsufficientEvidence', evidenceCount: 0, centralSeconds: null, lowerSeconds: null, upperSeconds: null }
  const get = vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValue(data)
  const save = vi.spyOn(api.me.privateCoachPilot, 'recordingFeedback').mockRejectedValueOnce(new Error('Try this save again.'))
  const apply = vi.spyOn(api.me.privateCoachPilot, 'apply')
  const changed = vi.fn()
  const view = () => <AuthContext.Provider value={auth}><PrivateCoachPilotPanel planId={data.planId} today="2026-10-18" units="km" controls onPlanChanged={changed} /></AuthContext.Provider>
  const first = render(view())
  await user.click(await screen.findByRole('button', { name: 'Review run evidence' }))
  const evidence = screen.getByText(/Recent training and recorded efforts/).closest('details')!
  expect(evidence).toHaveAttribute('open')
  expect(within(evidence).getByRole('heading', { name: 'Your available training' })).toHaveFocus()
  expect(within(evidence).getByText('Hold intensity for now')).toBeVisible()
  const form = within(evidence).getByLabelText('Hard effort (8–10)')
  expect(form).toHaveValue('')
  expect(within(evidence).queryByLabelText('Date')).not.toBeInTheDocument()
  await user.selectOptions(form, '9')
  const confirm = within(evidence).getByRole('button', { name: 'Use elapsed time as a hard result' })
  await user.click(confirm)
  await screen.findByRole('alert')
  expect(form).toHaveValue('9')
  const next = { ...data, outlook: { ...privateCoachFixture().outlook, projectionOnly: true },
    importedTraining: { ...data.importedTraining, recordings: data.importedTraining.recordings.map(run => ({ ...run, used: true, hasFeedback: true, effort: 9 })) } }
  save.mockResolvedValueOnce(next)
  await user.click(confirm)
  await waitFor(() => expect(within(evidence).getByRole('status')).toHaveTextContent('your plan is unchanged'))
  expect(save).toHaveBeenCalledTimes(2)
  expect(save).toHaveBeenLastCalledWith('synthetic-token', { activityId: 'synthetic-recording', hardEffort: true, effort: 9 }, expect.any(AbortSignal))
  expect(screen.getByText('Provisional speed projection')).toBeVisible()
  expect(screen.getByText('Race-distance readiness is uncertain')).toBeVisible()
  expect(apply).not.toHaveBeenCalled(); expect(changed).not.toHaveBeenCalled()
  first.unmount()
  get.mockResolvedValueOnce(next)
  render(view())
  await user.click(await screen.findByRole('button', { name: 'Review run evidence' }))
  expect(screen.getByText(/Included in projection/)).toBeVisible()
  const remove = vi.spyOn(api.me.privateCoachPilot, 'removeRecordingFeedback').mockResolvedValueOnce(data)
  await user.click(screen.getByRole('button', { name: 'Clear my classification' }))
  await waitFor(() => expect(remove).toHaveBeenCalledTimes(1))
  expect(remove).toHaveBeenCalledWith('synthetic-token', 'synthetic-recording', expect.any(AbortSignal))
  expect(apply).not.toHaveBeenCalled()
})

it('refreshes the actual Home outlook when a recording disappears and reopens the owner evidence in Plan', async () => {
  const { Home } = await import('../runner-home/Home')
  const { PlanView } = await import('../plan/PlanView')
  const { journeyOf } = await import('../journey/journey-fixtures')
  const data = { ...privateCoachFixture(), importedTraining: privateTrainingFixture() }
  const empty = { ...data, importedTraining: { ...data.importedTraining, runs: 0, stravaRuns: 0, recordings: [], expiresAt: null },
    outlook: { ...data.outlook, status: 'InsufficientEvidence' as const, evidenceCount: 0, lowerSeconds: null, upperSeconds: null, centralSeconds: null } }
  const get = vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValue(data)
  const noop = () => {}
  const run = { id: 'synthetic-recording', localDate: '2026-10-17', startedAt: '2026-10-17T06:00:00Z', kind: 'Run', distanceKm: 5,
    movingSeconds: 1500, source: { kind: 'Strava', viewUrl: null, cachedUntil: data.importedTraining.expiresAt } } as import('../../lib/types').ActivitySummary
  const props = { runner: { id: 'synthetic-pilot-owner', displayName: 'Synthetic runner' } as import('../../lib/types').Runner,
    units: 'km' as const, today: '2026-10-18', current: { id: data.planId, name: 'Synthetic plan', inputs: {} as import('../account/useCurrentPlan').CurrentPlan['inputs'] },
    initialPlan: { id: data.planId, plan: data.plan }, onOpenPlan: noop, onBuildPlan: noop, onOpenRun: noop, onOpenRuns: noop, onOpenAccount: noop,
    journey: { state: { kind: 'ready' as const, journey: journeyOf([]), refreshFailed: false }, actions: {} as import('../journey/useJourney').JourneyActions } }
  const home = (runs: import('../../lib/types').ActivitySummary[]) => <AuthContext.Provider value={auth}><Home {...props} runs={runs} /></AuthContext.Provider>
  const mounted = render(home([run]))
  const banner = await screen.findByRole('region', { name: 'Your training outlook' })
  expect(banner).toHaveTextContent('Reviewed 12 available runs')
  const reads = get.mock.calls.length
  get.mockResolvedValue(empty)
  mounted.rerender(home([]))
  await waitFor(() => expect(get.mock.calls.length).toBeGreaterThan(reads))
  await waitFor(() => expect(screen.getByRole('region', { name: 'Your training outlook' })).toHaveTextContent('No current race-time estimate yet'))
  mounted.unmount()
  render(<AuthContext.Provider value={auth}><PlanView plan={data.plan} journeyPlanId={data.planId} today="2026-10-18" units="km" shareUrl="https://taperday.test/plan" runs={[]} /></AuthContext.Provider>)
  const user = userEvent.setup()
  await user.click(await screen.findByRole('button', { name: 'Review run evidence' }))
  expect(screen.getByRole('heading', { name: 'Your available training' })).toBeVisible()
  expect(screen.getByText(/No suitable recordings are currently available here/)).toBeVisible()
})
