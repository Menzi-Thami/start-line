import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { LifeChange, LifeProposal } from '../../lib/types'
import { planFixture } from '../../test/server'
import { MoveRunDialog } from './MoveRunDialog'

const from = planFixture.weeks.flatMap(w => w.sessions).find(s => s.type !== 'Race' && s.type !== 'Strength')!.date
const target = new Date(Date.parse(from + 'T12:00:00Z') + 86400000).toISOString().slice(0, 10)
const proposed = (changes: LifeProposal['changes'], targets: string[] = []) =>
  ({ token: 'A'.repeat(64), changes, moveTargets: targets, proposed: planFixture }) as LifeProposal
const moved = [{
  appliedOn: from, date: target, movedFrom: from, originalType: 'Easy', originalTitle: 'Easy run',
  originalKm: 4.5, easyKm: 4.5,
}] as LifeProposal['changes']

describe('Move Run confirmation dialog', () => {
  it('previews a drop, then requires explicit confirmation before saving', async () => {
    const preview = vi.fn(async (_change: LifeChange) => proposed(moved))
    const apply = vi.fn(async () => {})
    const restore = vi.fn(async () => {})
    render(<MoveRunDialog from={from} to={target} plan={planFixture} units="km" actions={{ preview, apply, restore }} onClose={() => {}} />)
    expect(await screen.findByRole('dialog', { name: 'Move this run?' })).toBeVisible()
    expect(await screen.findByRole('button', { name: 'Move run' })).toBeEnabled()
    expect(apply).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Move run' }))
    await waitFor(() => expect(apply).toHaveBeenCalledWith({ situation: 'MoveRun', date: from, moveTo: target, canRun: true }, 'A'.repeat(64)))
    expect(await screen.findByText('Saved! Your training calendar has been updated.')).toBeVisible()
    fireEvent.click(screen.getByRole('button', { name: 'Undo' }))
    await waitFor(() => expect(restore).toHaveBeenCalledWith([target]))
  })

  // Staging QA, 21 Nov 2026: after a move the plan reloads with the run on its new day and new actions. The dialog asked
  // about the old, now empty day again and showed the server's refusal next to "Saved!".
  it('does not ask about the old day again when the plan reloads after a move', async () => {
    const preview = vi.fn(async (_change: LifeChange) => proposed(moved))
    const apply = vi.fn(async () => {})
    const props = { from, units: 'km' as const, onClose: () => {} }
    const { rerender } = render(<MoveRunDialog {...props} plan={planFixture} actions={{ preview, apply, restore: async () => {} }} />)
    fireEvent.click(await screen.findByRole('button', { name: 'Move run' }))
    expect(await screen.findByText('Saved! Your training calendar has been updated.')).toBeVisible()

    const reloaded = { ...planFixture, weeks: planFixture.weeks.map(w => ({ ...w, sessions: w.sessions.map(s => s.date === from ? { ...s, date: target } : s) })) }
    const refused = vi.fn(async (_change: LifeChange): Promise<LifeProposal> => { throw new Error("Choose a run from today to the end of this week that isn't done yet.") })
    rerender(<MoveRunDialog {...props} plan={reloaded} actions={{ preview: refused, apply, restore: async () => {} }} />)
    await new Promise(resolve => setTimeout(resolve, 0))
    expect(refused).not.toHaveBeenCalled()
    expect(screen.queryByText(/Choose a run from today/)).not.toBeInTheDocument()
    expect(screen.getByText('Saved! Your training calendar has been updated.')).toBeVisible()
  })

  it('offers eligible days in the same pop-up when a drop is invalid', async () => {
    const preview = vi.fn(async (change: LifeChange) => {
      if (change.moveTo) throw new Error('Choose one of the days offered.')
      return proposed([], [target])
    })
    const apply = vi.fn(async () => {})
    render(<MoveRunDialog from={from} to={target} plan={planFixture} units="km" actions={{ preview, apply, restore: async () => {} }} onClose={() => {}} />)
    expect(await screen.findByRole('alert')).toHaveTextContent('is not available')
    expect(await screen.findByRole('group', { name: 'Available dates' })).toBeVisible()
    expect(apply).not.toHaveBeenCalled()
  })

  it('turns a drop onto another run into a swap, and nothing is saved until it is confirmed', async () => {
    const runs = planFixture.weeks.flatMap(w => w.sessions).filter(s => s.type !== 'Race' && s.type !== 'Strength')
    const [first, second] = [runs[0]!, runs.find(s => s.date !== runs[0]!.date)!]
    const swapped = [
      { appliedOn: first.date, date: first.date, originalType: first.type, originalTitle: first.title, originalKm: first.distanceKm, easyKm: null },
      { appliedOn: first.date, date: second.date, originalType: second.type, originalTitle: second.title, originalKm: second.distanceKm, easyKm: null },
      { appliedOn: first.date, date: second.date, movedFrom: first.date, originalType: first.type, originalTitle: first.title, originalKm: first.distanceKm, easyKm: first.distanceKm },
      { appliedOn: first.date, date: first.date, movedFrom: second.date, originalType: second.type, originalTitle: second.title, originalKm: second.distanceKm, easyKm: second.distanceKm },
    ] as LifeProposal['changes']
    const preview = vi.fn(async (_change: LifeChange) => proposed(swapped))
    const apply = vi.fn(async () => {})
    const restore = vi.fn(async () => {})
    render(<MoveRunDialog from={first.date} to={second.date} plan={planFixture} units="km" actions={{ preview, apply, restore }} onClose={() => {}} />)
    expect(await screen.findByRole('dialog', { name: 'Swap these runs?' })).toBeVisible()
    expect(preview).toHaveBeenCalledWith({ situation: 'SwapRuns', date: first.date, moveTo: second.date, canRun: true })
    expect(screen.getByText('Both workouts stay the same. They trade days.')).toBeVisible()
    expect(apply).not.toHaveBeenCalled()
    fireEvent.click(await screen.findByRole('button', { name: 'Swap runs' }))
    await waitFor(() => expect(apply).toHaveBeenCalledWith({ situation: 'SwapRuns', date: first.date, moveTo: second.date, canRun: true }, 'A'.repeat(64)))
    expect(await screen.findByRole('heading', { name: 'Runs swapped' })).toBeVisible()
    fireEvent.click(screen.getByRole('button', { name: 'Undo' }))
    await waitFor(() => expect(restore).toHaveBeenCalledWith([first.date, second.date]))
  })

  it('offers runs to swap with next to free days when a drop is not allowed', async () => {
    const preview = vi.fn(async (change: LifeChange) => {
      if (change.moveTo) throw new Error('Choose one of the days offered.')
      return change.situation === 'SwapRuns' ? proposed([], [target]) : proposed([], [])
    })
    render(<MoveRunDialog from={from} to={target} plan={planFixture} units="km" actions={{ preview, apply: async () => {}, restore: async () => {} }} onClose={() => {}} />)
    const swaps = await screen.findByRole('group', { name: 'Runs to swap with' })
    expect(screen.queryByRole('group', { name: 'Available dates' })).not.toBeInTheDocument()
    fireEvent.click(swaps.querySelector('button')!)
    await waitFor(() => expect(preview).toHaveBeenCalledWith({ situation: 'SwapRuns', date: from, moveTo: target, canRun: true }))
  })

  it('opens over the screen, outside the plan, so nothing around the plan can pin it out of view', async () => {
    const preview = vi.fn(async (_change: LifeChange) => proposed(moved))
    render(<section className="plan plan-reveal"><MoveRunDialog from={from} to={target} plan={planFixture} units="km" actions={{ preview, apply: async () => {}, restore: async () => {} }} onClose={() => {}} /></section>)
    const dialog = await screen.findByRole('dialog', { name: 'Move this run?' })
    expect(dialog.closest('.plan')).toBeNull()
    expect(dialog.parentElement?.parentElement).toBe(document.body)
  })

  it('allows a private runner to reconsider race eve and gym conflicts without saving', async () => {
    const base = planFixture.weeks[0]!.sessions[0]!
    const race = { ...planFixture.race, date: new Date(Date.parse(target) + 86400000).toISOString().slice(0, 10) }
    const gym = { ...base, type: 'Strength' as const, gym: 'Lower' as const }
    const plan = { ...planFixture, race, isPrivate: true, weeks: [{ ...planFixture.weeks[0]!, sessions: [
      { ...gym, date: from }, { ...gym, date: target }, { ...base, type: 'Intervals' as const, date: from },
    ] }] }
    const preview = vi.fn(async (change: LifeChange) => change.moveTo
      ? { ...proposed([{ ...moved[0]!, originalType: 'Intervals' as const }]), proposed: plan }
      : proposed([], [target]))
    const apply = vi.fn(async () => {})
    render(<MoveRunDialog from={from} to={target} plan={plan} units="km" actions={{ preview, apply, restore: async () => {} }} onClose={() => {}} />)
    const warning = await screen.findByRole('note')
    expect(warning).toHaveTextContent('day before your race')
    expect(warning).toHaveTextContent('lower-body training')
    expect(warning).toHaveTextContent('also have strength')
    fireEvent.click(screen.getByText('Choose another day'))
    expect(await screen.findByRole('group', { name: 'Available dates' })).toBeVisible()
    expect(apply).not.toHaveBeenCalled()
  })

  // R17: a long run moved next to a hard session keeps the runner's chosen day, with a warning, and nothing moves twice.
  it('warns about back-to-back hard sessions but keeps the day the runner chose', async () => {
    const base = planFixture.weeks[0]!.sessions.find(s => s.type !== 'Race' && s.type !== 'Strength')!
    const dayBefore = new Date(Date.parse(target + 'T12:00:00Z') - 86400000).toISOString().slice(0, 10)
    const longRun = { ...base, type: 'LongRun', title: 'Long run', distanceKm: 14, date: target } as typeof base
    const tempo = { ...base, type: 'Tempo', title: 'Tempo run', distanceKm: 8, date: dayBefore } as typeof base
    const proposedPlan = { ...planFixture, weeks: [{ ...planFixture.weeks[0]!, sessions: [tempo, longRun] }] }
    const changes = [{ appliedOn: from, date: target, movedFrom: from, originalType: 'LongRun', originalTitle: 'Long run', originalKm: 14, easyKm: 14 }] as LifeProposal['changes']
    const preview = vi.fn(async () => ({ token: 'A'.repeat(64), changes, moveTargets: [], proposed: proposedPlan }) as LifeProposal)
    const apply = vi.fn(async () => {})
    render(<MoveRunDialog from={from} to={target} plan={planFixture} units="km" actions={{ preview, apply, restore: async () => {} }} onClose={() => {}} />)

    expect(await screen.findByRole('note')).toHaveTextContent('This creates back-to-back hard sessions.')
    expect(screen.getByRole('note')).toHaveTextContent('Tempo run')
    expect(screen.getByRole('note')).toHaveTextContent('Long run')
    expect(apply).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Move anyway' }))
    await waitFor(() => expect(apply).toHaveBeenCalledWith({ situation: 'MoveRun', date: from, moveTo: target, canRun: true }, 'A'.repeat(64)))
    expect(apply).toHaveBeenCalledTimes(1)
  })
})
