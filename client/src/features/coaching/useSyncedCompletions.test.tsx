import { renderHook, waitFor, act } from '@testing-library/react'
import { expect, it, vi } from 'vitest'
import type { ReactNode } from 'react'
import { AuthContext, accountsOff } from '../../app/auth-context'
import { api } from '../../lib/api-client'
import type { SyncedCompletion } from '../../lib/types'
import { useSyncedCompletions } from './useSyncedCompletions'

it('hides the previous account’s live associations immediately even for the same plan id', async () => {
  const first = { ...accountsOff, getToken: async () => 'synthetic-first' }
  let auth = first
  let finish!: (value: SyncedCompletion[]) => void
  const read = vi.spyOn(api.me, 'stravaCompletions').mockResolvedValueOnce([{ date: '2030-04-20', sessionType: 'Easy', state: 'Recorded', activityId: 'synthetic-recording' } as SyncedCompletion])
    .mockImplementationOnce(() => new Promise(resolve => { finish = resolve }))
  try {
    const { result, rerender } = renderHook(() => useSyncedCompletions('synthetic-plan', ''), {
      wrapper: ({ children }: { children: ReactNode }) => <AuthContext.Provider value={auth}>{children}</AuthContext.Provider>,
    })
    await waitFor(() => expect(result.current.list).toHaveLength(1))
    auth = { ...first, getToken: async () => 'synthetic-second' }
    rerender()
    expect(result.current.list).toEqual([])
    await waitFor(() => expect(read).toHaveBeenCalledTimes(2))
    await act(async () => finish([]))
    expect(result.current.list).toEqual([])
  } finally { read.mockRestore() }
})
