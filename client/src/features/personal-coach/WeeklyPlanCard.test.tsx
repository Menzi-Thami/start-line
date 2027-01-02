import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { PersonalCoach, PrivateSession, WeeklyProposal } from '../../lib/types'
import { ApiError } from '../../lib/api-client'
import { PersonalCoachCard } from './PersonalCoachCard'

// A made-up week and plan: no runner's data.
const run = (date: string, km: number, title = 'Long run'): PrivateSession => ({
  id: `run-${date}`, date, type: 'LongRun', title, targetRpe: 4,
  steps: [{ kind: 'Run', distanceKm: km, durationSeconds: null, zone: 'LongRun', fastestSecondsPerKm: 365, slowestSecondsPerKm: 395, effort: 'easy', times: 1, steps: [] }],
})
const gym = (minutes: number, reduced: boolean): PrivateSession => ({
  id: 'gym-1', date: '2027-01-16', type: 'Strength', title: 'Lower body', targetRpe: 5, steps: [], gym: 'Lower', durationMinutes: minutes, reducedLoad: reduced,
})
const proposal: WeeklyProposal = {
  forWeek: '2027-01-11', source: 'Rules', expiresAfter: '2027-01-17', providerOutcome: 'rules_only',
  rationale: ['Recent running about 48 km a week; longest run in 30 days 24 km.'], uncertainty: [],
  goal: { goalSeconds: 13800, estimateFastSeconds: 12823, estimateSlowSeconds: 13617, confidence: 'medium', testPaceSecondsPerKm: 313, gaps: ['No 10 km time trial is scheduled before 21 Feb, so a faster goal can’t be confirmed.'] },
  edits: [
    { sessionId: 'run-2027-01-17', before: run('2027-01-17', 24), after: run('2027-01-17', 26), reason: '' },
    { sessionId: 'gym-1', before: gym(40, false), after: gym(30, true), reason: '' },
  ],
  weekKmBefore: 48, weekKmAfter: 51,
}
const coach = (status: 'Pending' | 'Accepted' = 'Pending', changes: PersonalCoach['changes'] = []): PersonalCoach => ({
  latest: {
    weekStart: '2027-01-04', verdict: 'Progress', easeSignals: [], flags: [], wins: [],
    signals: { plannedKm: 48, doneKm: 48, runsDone: 4, runsPlanned: 4, sleepHours: 7.2, restingHeartRateChange: 0 },
    change: { kind: 'WeeklyPlan', summary: 'Week of 11 Jan: 48 km to 51 km, 1 run adjusted, 1 gym session lighter.' }, timeTrial: null,
  },
  changes,
  suggestion: { weekStart: '2027-01-04', forWeek: '2027-01-11', kind: 'WeeklyPlan', summary: 'Week of 11 Jan: 48 km to 51 km, 1 run adjusted, 1 gym session lighter.', status, proposal },
})

describe('Weekly recommendation on Home', () => {
  it('shows the whole week before and after, the goal kept apart from a test pace, and one decision', async () => {
    const onAnswer = vi.fn().mockResolvedValue(undefined)
    render(<PersonalCoachCard coach={coach()} onAnswer={onAnswer} />)

    expect(screen.getByText(/48 km to 51 km/, { selector: 'strong' })).toBeTruthy()
    expect(screen.getByText('What changes (2)')).toBeTruthy()
    expect(screen.getByText(/Long run, 24 km → Long run, 26 km/)).toBeTruthy()
    expect(screen.getByText(/Lower body, 40 min → Lower body, 30 min, reduced load/)).toBeTruthy()
    expect(screen.getByText(/Race goal 3:50:00/)).toBeTruthy()
    expect(screen.getByText(/Worth testing in a controlled workout: 5:13\/km. Your goal stays as it is./)).toBeTruthy()
    expect(screen.getByText(/No 10 km time trial is scheduled/)).toBeTruthy()
    expect(screen.getByText('Made by Taperday’s training rules.')).toBeTruthy()

    fireEvent.click(screen.getByRole('button', { name: 'Accept changes' }))
    await waitFor(() => expect(onAnswer).toHaveBeenCalledWith('2027-01-04', true))
    fireEvent.click(screen.getByRole('button', { name: 'Keep current plan' }))
    await waitFor(() => expect(onAnswer).toHaveBeenCalledWith('2027-01-04', false))
  })

  it('names the new day when a gym session moves', () => {
    const moved = { ...proposal, edits: [{ sessionId: 'gym-1', before: gym(40, false), after: { ...gym(40, false), date: '2027-01-13' }, reason: '' }] }
    render(<PersonalCoachCard coach={{ ...coach(), suggestion: { ...coach().suggestion!, proposal: moved } }} />)
    expect(screen.getByText(/Lower body, 40 min → moved to Wed 13 Jan: Lower body, 40 min/)).toBeTruthy()
  })

  it('shows a gym session the runner moved on the day it is really on', () => {
    const eased = { ...proposal, edits: [{ sessionId: 'gym-1', before: gym(40, false), after: gym(25, true), reason: '', movedTo: '2027-01-14' }] }
    render(<PersonalCoachCard coach={{ ...coach(), suggestion: { ...coach().suggestion!, proposal: eased } }} />)
    expect(screen.getByText('Thu 14 Jan:')).toBeTruthy()
  })

  it('says why an accept was refused and keeps the decision open', async () => {
    const onAnswer = vi.fn().mockRejectedValue(new ApiError('Your plan, training or feedback changed since this recommendation.', 409))
    render(<PersonalCoachCard coach={coach()} onAnswer={onAnswer} />)
    fireEvent.click(screen.getByRole('button', { name: 'Accept changes' }))
    expect((await screen.findByRole('alert')).textContent).toContain('changed since this recommendation')
    expect(screen.getByRole('button', { name: 'Keep current plan' })).toBeTruthy()
  })

  it('labels a rules fallback honestly when the AI coach was not used', () => {
    render(<PersonalCoachCard coach={{ ...coach(), suggestion: { ...coach().suggestion!, proposal: { ...proposal, providerOutcome: 'timeout' } } }} />)
    expect(screen.getByText('Your AI coach wasn’t used this week, so Taperday’s training rules made this.')).toBeTruthy()
  })

  it('offers undo for an accepted week and hides it once undone', async () => {
    const onUndo = vi.fn().mockResolvedValue(undefined)
    const accepted = { weekStart: '2027-01-04', at: '2027-01-10T20:00:00Z', kind: 'WeeklyPlan', summary: 'Week of 11 Jan', undoable: true, edits: proposal.edits }
    const { rerender } = render(<PersonalCoachCard coach={coach('Accepted', [accepted])} onUndo={onUndo} />)
    expect(screen.queryByRole('button', { name: 'Accept changes' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Undo these changes' }))
    await waitFor(() => expect(onUndo).toHaveBeenCalledWith('2027-01-04'))

    rerender(<PersonalCoachCard coach={coach('Accepted', [{ ...accepted, undoable: false, undoneAt: '2027-01-10T21:00:00Z' }])} onUndo={onUndo} />)
    expect(screen.getByText('Undone.')).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'Undo these changes' })).toBeNull()
  })
  it('shows provisional feedback after a run and which runs are already on the watch', () => {
    const value = { ...coach(), afterRun: { date: '2027-01-10', session: 'Long run', at: '2027-01-10T10:00:00Z', lines: ['Felt 8/10 against 4/10 planned: harder than it should have.'], nextWeek: 'Nothing changes yet. Sunday’s review looks at the whole week.' } }
    value.suggestion = { ...value.suggestion!, onWatch: ['run-2027-01-17'] }
    render(<PersonalCoachCard coach={value} />)
    expect(screen.getByRole('heading', { name: 'After your run' })).toBeTruthy()
    expect(screen.getByText(/harder than it should have/)).toBeTruthy()
    expect(screen.getByText(/Provisional: Sunday’s review decides any change/)).toBeTruthy()
    expect(screen.getByText('Already on your watch: download it again after accepting.')).toBeTruthy()
  })
})
