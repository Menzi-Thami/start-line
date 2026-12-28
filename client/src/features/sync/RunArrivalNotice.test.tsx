import { act, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import type { ActivitySummary } from '../../lib/types'
import { RunArrivalNotice } from './RunArrivalNotice'

const run = { id: 'recent' } as ActivitySummary
afterEach(() => { vi.restoreAllMocks(); vi.useRealTimers() })

it('opens the imported run and clears its notice', () => {
  const dismiss = vi.fn()
  const open = vi.fn()
  render(<RunArrivalNotice run={run} onOpen={open} dismiss={dismiss} />)
  fireEvent.click(screen.getByRole('button', { name: 'View run' }))
  expect(open).toHaveBeenCalledWith(run.id)
  expect(dismiss).toHaveBeenCalledOnce()
})

it('starts the dismissal timer only on returning to the foreground', () => {
  vi.useFakeTimers()
  const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden')
  const dismiss = vi.fn()
  render(<RunArrivalNotice run={run} onOpen={vi.fn()} dismiss={dismiss} />)
  act(() => { vi.advanceTimersByTime(15000) })
  expect(dismiss).not.toHaveBeenCalled()
  visibility.mockReturnValue('visible')
  fireEvent(document, new Event('visibilitychange'))
  act(() => { vi.advanceTimersByTime(12000) })
  expect(dismiss).toHaveBeenCalledOnce()
})
