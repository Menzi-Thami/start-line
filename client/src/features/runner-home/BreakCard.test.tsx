import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import type { BreakPreview, BreakRequest, TrainingBreak } from '../../lib/types'
import { planFixture } from '../../test/server'
import { BreakCard } from './BreakCard'

const rest: TrainingBreak = { id: 'break-1', from: '2026-10-20', back: '2026-10-30', reason: 'Holiday', activity: 'Rest', days: null, return: 'ReducedWeek', welcomedBack: null, enteredOn: null }

function setup(today: string, over: Partial<TrainingBreak> = {}) {
  const figures = { goal: '00:25:00', feasibility: 'Realistic', raceDate: planFixture.race.date, returnWeekKm: 24, firstLongRunKm: 10, firstLongRunOn: null } as const
  const actions = {
    preview: vi.fn(async (asked: BreakRequest): Promise<BreakPreview> => ({ token: 'T'.repeat(64), from: asked.from, back: asked.back, days: 4, daysToRace: 30, return: 'EaseBack', rebuilt: false,
      canMoveRace: false, clearsChanges: false, suggestedGoal: null, before: figures, after: figures })),
    save: vi.fn().mockResolvedValue(undefined), cancel: vi.fn().mockResolvedValue(undefined), welcomeBack: vi.fn().mockResolvedValue(undefined),
  }
  render(<BreakCard plan={{ ...planFixture, breaks: [{ ...rest, ...over }] }} today={today} units="km" actions={actions} />)
  return { actions, user: userEvent.setup() }
}

describe('Home on a break', () => {
  it('says when training resumes and lets the runner come back today', async () => {
    const { actions, user } = setup('2026-10-24')
    expect(screen.getByRole('heading', { name: 'You’re on a training break' })).toBeVisible()
    expect(screen.getByText(/Your training resumes on .*30 October.* 6 days remaining\./)).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Resume early' }))
    expect(screen.getByLabelText('Back to training on')).toHaveValue('2026-10-24')
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    await user.click(await screen.findByRole('button', { name: 'Confirm break' }))
    expect(actions.save).toHaveBeenCalledWith(expect.objectContaining({ id: 'break-1', from: '2026-10-20', back: '2026-10-24' }), 'T'.repeat(64))
  })

  it('takes a break that only starts today away again', async () => {
    const { actions, user } = setup('2026-10-20')
    await user.click(screen.getByRole('button', { name: 'Resume early' }))
    expect(actions.cancel).toHaveBeenCalledExactlyOnceWith('break-1')
  })

  it('welcomes the runner back, and stops asking once they’re ready', async () => {
    const { actions, user } = setup('2026-10-30')
    expect(screen.getByRole('heading', { name: 'Welcome back! How are you feeling?' })).toBeVisible()
    await user.click(screen.getByRole('button', { name: 'Ready to train' }))
    expect(actions.welcomeBack).toHaveBeenCalledExactlyOnceWith('break-1')
  })

  it.each([['2026-10-30', { id: 'break-1', from: '2026-10-20' }], ['2026-11-01', { id: null, from: '2026-11-01' }]])('gives more time from %s', async (today, expected) => {
    const { actions, user } = setup(today)
    await user.click(screen.getByRole('button', { name: 'Need more time' }))
    await user.click(screen.getByRole('button', { name: 'Show what changes' }))
    expect(actions.preview).toHaveBeenCalledWith(expect.objectContaining(expected))
  })

  it('shows nothing before a break, or once the runner has answered', () => {
    setup('2026-10-19')
    setup('2026-10-30', { welcomedBack: '2026-10-30' })
    expect(screen.queryByRole('region')).toBeNull()
  })
})
