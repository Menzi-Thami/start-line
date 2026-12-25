import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import type { CheckInRequest, Session } from '../../lib/types'
import { PostRunRating } from './PostRunRating'
import type { SessionCoach } from './useCheckIns'

// A made-up run: no runner's data.
const easy: Session = { date: '2026-11-24', type: 'Easy', title: 'Easy run', distanceKm: 7.5, zone: 'Easy', detail: '', purpose: '', exercises: [], steps: [] } as Session

function setup(recoveryQuestions: boolean) {
  const saves: CheckInRequest[] = []
  const coach: SessionCoach = {
    today: '2026-11-24', units: 'km', get: () => undefined, remove: vi.fn(), recoveryQuestions,
    save: async (_session, answers) => { saves.push(answers) },
  }
  render(<PostRunRating session={easy} coach={coach} quickTick />)
  return { saves, user: userEvent.setup() }
}

describe('the private coach’s recovery questions', () => {
  it('are not asked of other runners', async () => {
    const { user } = setup(false)
    await user.click(screen.getByText('More details'))
    expect(screen.queryByText('How do your legs feel?')).toBeNull()
    expect(screen.queryByLabelText(/I’m ill/)).toBeNull()
  })

  it('save soreness, illness and cramps with the rating', async () => {
    const { saves, user } = setup(true)
    await user.click(screen.getByText('More details'))
    await user.click(screen.getByLabelText('Very sore'))
    await user.click(screen.getByLabelText(/I’m ill/))
    await user.click(screen.getByLabelText('I had cramps'))
    await user.click(screen.getByRole('radio', { name: '4, Comfortable' }))
    await user.click(screen.getByRole('button', { name: /Save/ }))

    expect(saves).toHaveLength(1)
    expect(saves[0]).toMatchObject({ status: 'Done', effort: 4, soreness: 'Heavy', ill: true, cramps: true })
  })
})
