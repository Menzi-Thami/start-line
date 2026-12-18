import { act, renderHook } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { AuthContext, type Auth } from '../../app/auth-context'
import { api, ApiError } from '../../lib/api-client'
import type { PrivateCoachPilot } from '../../lib/types'
import { planFixture } from '../../test/server'
import { usePrivateCoachPilot } from './use-private-coach-pilot'

function account(id: string, token: string | null = `token-${id}`): Auth {
  return {
    enabled: true, loading: false, sessionReady: true,
    account: { id, name: 'Synthetic runner', email: null }, error: null,
    signIn: vi.fn(), signUp: vi.fn(), signOut: vi.fn(), getToken: () => Promise.resolve(token),
  }
}

function pilot(planId = 'pilot-plan-a', summary = 'Synthetic current estimate'): PrivateCoachPilot {
  return {
    planId, consent: { assistantAccess: false, autoEase: false }, benchmarks: [], revisions: [],
    plan: { ...planFixture, isPrivate: true, race: { ...planFixture.race, name: 'Synthetic pilot race', date: '2030-08-18' } },
    outlook: {
      status: 'Estimate', goalVerdict: 'Stretch', goalSeconds: 3600,
      lowerSeconds: 3900, upperSeconds: 4200, centralSeconds: 4050,
      confidence: 'Low', evidenceCount: 1, latestResultDate: '2030-04-18', summary,
      reasons: ['One synthetic timed benchmark is available.'],
    },
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason: Error) => void
  const promise = new Promise<T>((done, fail) => { resolve = done; reject = fail })
  return { promise, resolve, reject }
}

const settle = () => act(async () => { await Promise.resolve() })

function setup(initialPlanId: string | null = 'pilot-plan-a', initialOwner = account('runner-a')) {
  let owner = initialOwner
  let planId = initialPlanId
  const hook = renderHook(({ currentPlanId }) => usePrivateCoachPilot(currentPlanId), {
    initialProps: { currentPlanId: planId },
    wrapper: ({ children }: { children: ReactNode }) => <AuthContext.Provider value={owner}>{children}</AuthContext.Provider>,
  })
  return {
    ...hook,
    changeScope(nextPlanId: string | null, nextOwner = owner) {
      owner = nextOwner
      planId = nextPlanId
      hook.rerender({ currentPlanId: planId })
    },
  }
}

afterEach(() => vi.restoreAllMocks())

describe('the private coach pilot session scope', () => {
  it('removes a prior estimate while refreshing and after a failed refresh', async () => {
    const get = vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValueOnce(pilot())
    const { result } = setup()
    await settle()
    expect(result.current.state).toEqual({ kind: 'ready', data: pilot() })

    const refresh = deferred<PrivateCoachPilot>()
    get.mockReturnValueOnce(refresh.promise)
    act(() => result.current.retry())
    expect(result.current.state).toEqual({ kind: 'loading' })
    await settle()
    await act(async () => refresh.reject(new Error('Outlook is unavailable')))

    expect(result.current.state).toEqual({ kind: 'error', message: 'Outlook is unavailable' })
    expect(result.current.state).not.toHaveProperty('data')
  })

  it('hides a pilot that is unavailable for this runner', async () => {
    vi.spyOn(api.me.privateCoachPilot, 'get').mockRejectedValue(new ApiError('Not found', 404))
    const { result } = setup()
    await settle()

    expect(result.current.state).toEqual({ kind: 'hidden' })
  })

  it('aborts the previous identity’s pending read and never shows its late estimate for the same plan id', async () => {
    const oldRead = deferred<PrivateCoachPilot>()
    const newRead = deferred<PrivateCoachPilot>()
    const get = vi.spyOn(api.me.privateCoachPilot, 'get')
      .mockResolvedValueOnce(pilot('pilot-plan-a', 'Previous identity estimate'))
      .mockReturnValueOnce(oldRead.promise)
      .mockReturnValueOnce(newRead.promise)
    const { result, changeScope } = setup()
    await settle()
    expect(result.current.state.kind).toBe('ready')

    act(() => result.current.retry())
    await settle()
    const oldSignal = get.mock.calls[1]![1]!
    changeScope('pilot-plan-a', account('runner-b'))
    expect(result.current.state).toEqual({ kind: 'loading' })
    expect(oldSignal.aborted).toBe(true)
    await settle()
    expect(get).toHaveBeenLastCalledWith('token-runner-b', expect.any(AbortSignal))

    await act(async () => oldRead.resolve(pilot('pilot-plan-a', 'Late previous identity estimate')))
    expect(result.current.state).toEqual({ kind: 'loading' })
    const fresh = pilot('pilot-plan-a', 'Current identity estimate')
    await act(async () => newRead.resolve(fresh))
    expect(result.current.state).toEqual({ kind: 'ready', data: fresh })
  })

  it('aborts a previous plan read and ignores its late response after opening a different plan', async () => {
    const oldRead = deferred<PrivateCoachPilot>()
    const fresh = pilot('pilot-plan-b', 'New plan estimate')
    const get = vi.spyOn(api.me.privateCoachPilot, 'get')
      .mockReturnValueOnce(oldRead.promise).mockResolvedValueOnce(fresh)
    const { result, changeScope } = setup()
    await settle()
    const oldSignal = get.mock.calls[0]![1]!

    changeScope('pilot-plan-b')
    expect(result.current.state).toEqual({ kind: 'loading' })
    expect(oldSignal.aborted).toBe(true)
    await settle()
    expect(result.current.state).toEqual({ kind: 'ready', data: fresh })

    await act(async () => oldRead.resolve(pilot('pilot-plan-a', 'Late old plan estimate')))
    expect(result.current.state).toEqual({ kind: 'ready', data: fresh })
  })

  it('does not accept an API response belonging to a different current plan', async () => {
    vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValue(pilot('unrelated-plan'))
    const { result } = setup()
    await settle()

    expect(result.current.state).toEqual({ kind: 'hidden' })
  })

  it('reports a missing token without making an unauthenticated request', async () => {
    const get = vi.spyOn(api.me.privateCoachPilot, 'get')
    const { result } = setup('pilot-plan-a', account('runner-a', null))
    await settle()

    expect(result.current.state).toEqual({ kind: 'error', message: 'Sign in again to see your training outlook.' })
    expect(get).not.toHaveBeenCalled()
  })

  it('retries a failed read and reads fresh data after reopening instead of using a device cache', async () => {
    const current = pilot('pilot-plan-a', 'Estimate returned by retry')
    const get = vi.spyOn(api.me.privateCoachPilot, 'get')
      .mockRejectedValueOnce(new Error('Temporary read failure')).mockResolvedValueOnce(current)
    const first = setup()
    await settle()
    expect(first.result.current.state.kind).toBe('error')

    act(() => first.result.current.retry())
    await settle()
    expect(first.result.current.state).toEqual({ kind: 'ready', data: current })
    first.unmount()

    const reload = deferred<PrivateCoachPilot>()
    get.mockReturnValueOnce(reload.promise)
    const reopened = setup()
    expect(reopened.result.current.state).toEqual({ kind: 'loading' })
    await settle()
    const fresh = pilot('pilot-plan-a', 'Fresh estimate after reopening')
    await act(async () => reload.resolve(fresh))
    expect(reopened.result.current.state).toEqual({ kind: 'ready', data: fresh })
    expect(get).toHaveBeenCalledTimes(3)
  })

  it.each(['signed-out', 'unverified-session', 'no-plan'])(
    'keeps the pilot hidden and makes no read for %s', async state => {
      const get = vi.spyOn(api.me.privateCoachPilot, 'get')
      const owner = account('runner-a')
      if (state === 'signed-out') owner.account = null
      if (state === 'unverified-session') owner.sessionReady = false
      const { result } = setup(state === 'no-plan' ? null : 'pilot-plan-a', owner)
      await settle()

      expect(result.current.state).toEqual({ kind: 'hidden' })
      expect(get).not.toHaveBeenCalled()
    },
  )
})

describe('available recording evidence', () => {
  it('invalidates a snapshot immediately when source or effort evidence changes', async () => {
    const owner = account('runner-a')
    const pending = deferred<PrivateCoachPilot>()
    vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValueOnce(pilot()).mockReturnValueOnce(pending.promise)
    const { result, rerender } = renderHook(({ evidence }) => usePrivateCoachPilot('pilot-plan-a', evidence), {
      initialProps: { evidence: 'original-recordings' },
      wrapper: ({ children }: { children: ReactNode }) => <AuthContext.Provider value={owner}>{children}</AuthContext.Provider>,
    })
    await settle()
    expect(result.current.state.kind).toBe('ready')
    rerender({ evidence: 'source-deleted-or-rpe-updated' })
    expect(result.current.state.kind).toBe('loading')
    await settle()
    await act(async () => pending.resolve(pilot('pilot-plan-a', 'Reassessed from current sources')))
    expect(result.current.state).toEqual({ kind: 'ready', data: pilot('pilot-plan-a', 'Reassessed from current sources') })
  })

  it('never lets a refresh response undo a successful recording classification', async () => {
    const old = deferred<PrivateCoachPilot>()
    const get = vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValueOnce(pilot()).mockReturnValueOnce(old.promise)
    const { result } = setup()
    await settle()
    act(() => window.dispatchEvent(new Event('focus')))
    await settle()
    expect(get).toHaveBeenCalledTimes(2)
    const saved = pilot('pilot-plan-a', 'Fresh result after own confirmation')
    await act(async () => {
      const next = await result.current.run(async () => saved)
      result.current.replace(next)
    })
    await act(async () => old.resolve(pilot('pilot-plan-a', 'Obsolete pre-confirmation read')))
    expect(result.current.state).toEqual({ kind: 'ready', data: saved })
  })

  it('removes an expired source projection before refresh and never retains it on failure', async () => {
    vi.useFakeTimers()
    const { privateTrainingFixture } = await import('../../test/private-coach-fixture')
    const data = { ...pilot(), importedTraining: { ...privateTrainingFixture(), expiresAt: new Date(Date.now() + 1000).toISOString() } }
    const pending = deferred<PrivateCoachPilot>()
    vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValueOnce(data).mockReturnValueOnce(pending.promise)
    const { result } = setup()
    await settle()
    expect(result.current.state.kind).toBe('ready')
    await act(async () => { await vi.advanceTimersByTimeAsync(1001) })
    expect(result.current.state.kind).toBe('loading')
    await act(async () => pending.reject(new Error('Recording source unavailable')))
    expect(result.current.state).toEqual({ kind: 'error', message: 'Recording source unavailable' })
    vi.useRealTimers()
  })

  it('reads again on foreground and handles a disconnected source without keeping its estimate', async () => {
    const { privateTrainingFixture } = await import('../../test/private-coach-fixture')
    const first = { ...pilot(), importedTraining: privateTrainingFixture() }
    const disconnected = { ...pilot(), importedTraining: { ...privateTrainingFixture(), runs: 0, stravaRuns: 0, recordings: [], expiresAt: null, stravaStatus: 'NotConnected' },
      outlook: { ...pilot().outlook, status: 'InsufficientEvidence' as const, evidenceCount: 0, centralSeconds: null, lowerSeconds: null, upperSeconds: null } }
    const get = vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValueOnce(first).mockResolvedValueOnce(disconnected)
    const { result } = setup()
    await settle()
    act(() => window.dispatchEvent(new Event('focus')))
    await settle()
    expect(get).toHaveBeenCalledTimes(2)
    expect(result.current.state).toEqual({ kind: 'ready', data: disconnected })
  })
})


it('rejects an already-expired response without a zero-delay refresh loop when the client clock is ahead', async () => {
  vi.useFakeTimers()
  try {
    const { privateTrainingFixture } = await import('../../test/private-coach-fixture')
    const data = { ...pilot(), importedTraining: { ...privateTrainingFixture(), expiresAt: new Date(Date.now() - 1).toISOString() } }
    const get = vi.spyOn(api.me.privateCoachPilot, 'get').mockResolvedValue(data)
    const { result } = setup()
    await settle()
    expect(result.current.state.kind).toBe('error')
    await act(async () => { await vi.advanceTimersByTimeAsync(1000) })
    expect(get).toHaveBeenCalledTimes(1)
    expect(result.current.state).not.toHaveProperty('data')
  } finally { vi.useRealTimers() }
})
