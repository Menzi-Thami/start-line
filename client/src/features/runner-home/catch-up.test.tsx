import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import plan5k from '../../test/fixtures/plan-5k.json'
import { ApiError } from '../../lib/api-client'
import type { ActivitySummary, CheckIn, Session, TrainingPlan } from '../../lib/types'
import type { SessionCoach } from '../coaching/useCheckIns'
import { dismissPrompt } from '../coaching/rating-dismissal'
import { catchUp, promptKey, runsFromOtherDays } from './catch-up'
import { CatchUpCard } from './CatchUpCard'

afterEach(() => localStorage.clear())

// Week of 19 October: Tue 20 Fartlek 6.5, Thu 22 ProgressionRun 7.5, Sat 24 Easy 3, Sun 25 LongRun 6.5.
const plan = plan5k as unknown as TrainingPlan
const run = (localDate: string, distanceKm: number, overrides: Partial<ActivitySummary> = {}) =>
  ({ id: `run-${localDate}`, localDate, kind: 'Run', distanceKm, movingSeconds: distanceKm * 360, source: { kind: 'Upload' }, ...overrides }) as unknown as ActivitySummary
const tick = (date: string, sessionType: string, overrides: Partial<CheckIn> = {}) => ({ date, sessionType, status: 'Done', isAdditional: false, effort: 3, pain: 'None', ...overrides }) as CheckIn
const coachOn = (today: string, entries: CheckIn[] = [], overrides: Partial<SessionCoach> = {}): SessionCoach => ({
  today, units: 'km', entries, get: session => entries.find(entry => entry.date === session.date && entry.sessionType === session.type),
  save: vi.fn().mockResolvedValue(undefined), remove: vi.fn().mockResolvedValue(undefined), ...overrides,
})
const session = (date: string) => plan.weeks.flatMap(week => week.sessions).find(value => value.date === date && value.type !== 'Strength') as Session
/** Everything before this week answered, so only the week in question is open. */
const lastWeek = [tick('2026-10-13', 'Hills'), tick('2026-10-15', 'EasyWithStrides'), tick('2026-10-17', 'Easy'), tick('2026-10-18', 'LongRun')]
const ask = (today: string, runs: ActivitySummary[] | undefined, entries = lastWeek, over: TrainingPlan = plan, connected = true) => catchUp(over, runs, coachOn(today, entries), connected)

describe('catchUp', () => {
  it('asks how a run on its own day went for three days, then lets it go', () => {
    const runs = [run('2026-10-20', 6.4)]
    expect(ask('2026-10-21', runs)).toMatchObject({ kind: 'ran', session: { date: '2026-10-20' } })
    expect(ask('2026-10-23', runs)).toMatchObject({ kind: 'ran' })
    expect(ask('2026-10-24', runs)?.kind).not.toBe('ran')
    expect(ask('2026-10-21', runs, [...lastWeek, tick('2026-10-20', 'Fartlek')])).toBeNull()
  })

  it('suggests the closest planned run for a run on a free day', () => {
    expect(ask('2026-10-22', [run('2026-10-21', 6.8)])).toMatchObject({ kind: 'match', session: { date: '2026-10-20' }, run: { localDate: '2026-10-21' } })
    // Run early: Thursday's, today, was done yesterday.
    expect(ask('2026-10-22', [run('2026-10-21', 7.5)])).toMatchObject({ kind: 'match', session: { date: '2026-10-22' } })
  })

  it('does not suggest a match that would be a guess', () => {
    const kinds = (runs: ActivitySummary[], entries = lastWeek, over = plan) => ask('2026-10-21', runs, entries, over)?.kind
    expect(kinds([run('2026-10-21', 2)])).not.toBe('match') // Far shorter than Tuesday's.
    expect(kinds([run('2026-10-21', 6.5), run('2026-10-21', 5, { id: 'second' })])).not.toBe('match')
    expect(kinds([run('2026-10-21', 6.5, { kind: 'Other' })])).not.toBe('match')
    expect(kinds([run('2026-10-21', 6.5)], [...lastWeek, tick('2026-10-20', 'Fartlek', { status: 'Skipped' })])).toBeUndefined()
    expect(kinds([run('2026-10-21', 6.5)], [...lastWeek, tick('2026-10-21', 'Easy', { isAdditional: true, activityId: 'run-2026-10-21' })])).not.toBe('match')
    const moved = { ...plan, adjustments: [{ appliedOn: '2026-10-21', date: '2026-10-23', originalType: 'Fartlek', originalTitle: 'Fartlek', originalKm: 6.5, easyKm: null, movedFrom: '2026-10-20' }] } as TrainingPlan
    expect(kinds([run('2026-10-21', 6.5)], lastWeek, moved)).not.toBe('match')
  })

  it('still asks about a run that swapped in and was eased there, though the day’s own run was the same kind', () => {
    const change = { appliedOn: '2026-10-19', originalTitle: '', originalKm: 6.5, easyKm: 6.5 }
    const swapped = {
      ...plan,
      weeks: plan.weeks.map(week => ({ ...week, sessions: week.sessions.map(value => value.date === '2026-10-20' ? { ...value, type: 'Easy' } : value) })),
      adjustments: [
        { ...change, date: '2026-10-22', movedFrom: '2026-10-20', originalType: 'Easy' },
        { ...change, date: '2026-10-20', movedFrom: '2026-10-22', originalType: 'Fartlek', easyFastestSecondsPerKm: 330, easySlowestSecondsPerKm: 360 },
      ],
    } as TrainingPlan
    expect(ask('2026-10-21', [run('2026-10-21', 6.5)], lastWeek, swapped)).toMatchObject({ kind: 'match', session: { date: '2026-10-20' } })
  })

  it('only suggests days a weekday can name, so never last week’s Tuesday', () => {
    const open = [tick('2026-10-15', 'EasyWithStrides'), tick('2026-10-17', 'Easy'), tick('2026-10-18', 'LongRun'), tick('2026-10-20', 'Fartlek'), tick('2026-10-22', 'ProgressionRun')]
    expect(ask('2026-10-19', [run('2026-10-16', 6)], open)).toMatchObject({ kind: 'match', session: { date: '2026-10-13' } })
    expect(ask('2026-10-20', [run('2026-10-16', 6)], open)?.kind).not.toBe('match')
  })

  it('asks about a missed key run this week, never an easy one, and not while a run may still arrive', () => {
    const earlier = [run('2026-10-18', 6)]
    const entries = [...lastWeek, tick('2026-10-20', 'Fartlek')]
    expect(ask('2026-10-23', earlier, entries)).toMatchObject({ kind: 'missed', session: { date: '2026-10-22' } })
    expect(ask('2026-10-23', undefined, entries)).toBeNull()
    expect(ask('2026-10-23', earlier, entries, plan, false)).toBeNull()
    expect(ask('2026-10-25', earlier, [...entries, tick('2026-10-22', 'ProgressionRun')])).toBeNull() // Saturday was easy.
    expect(ask('2026-10-26', earlier, entries)).toBeNull() // Last week is over.
    // Logged by hand as an extra run: they did run that day.
    expect(ask('2026-10-23', earlier, [...entries, tick('2026-10-22', 'Easy', { isAdditional: true })])).toBeNull()
    dismissPrompt('missed.2026-10-22.ProgressionRun')
    expect(ask('2026-10-23', earlier, entries)).toBeNull()
  })

  it('asks what happened after a week without a run, but not of someone who never logs, and not around a break', () => {
    const quiet = ask('2026-10-26', [])
    expect(quiet).toMatchObject({ kind: 'quiet', last: '2026-10-18', from: '2026-10-20', days: 7 })
    expect(ask('2026-10-25', [])?.kind).not.toBe('quiet')
    expect(ask('2026-10-26', [], [])).toBeNull()
    const rest = { id: 'b', from: '2026-10-19', back: '2026-10-24', reason: 'Illness', activity: 'Rest' }
    expect(ask('2026-10-26', [], lastWeek, { ...plan, breaks: [rest] } as unknown as TrainingPlan)?.kind).not.toBe('quiet')
    expect(ask('2026-10-22', [], lastWeek, { ...plan, breaks: [rest] } as unknown as TrainingPlan)).toBeNull()
    dismissPrompt(promptKey(quiet!))
    expect(ask('2026-10-26', [])).toBeNull()
    // Quiet again after a break: counted, and dated, from when they were back.
    const over = { ...plan, breaks: [{ ...rest, from: '2026-10-19', back: '2026-10-22' }] } as unknown as TrainingPlan
    expect(ask('2026-10-28', [], lastWeek, over)?.kind).not.toBe('quiet')
    expect(ask('2026-10-29', [], lastWeek, over)).toMatchObject({ kind: 'quiet', from: '2026-10-22', days: 7 })
  })

  it('offers runs from up to six days away by hand, whatever their length', () => {
    const runs = [run('2026-10-21', 2), run('2026-10-26', 9), run('2026-10-27', 7), run('2026-10-18', 6)]
    expect(runsFromOtherDays(plan, session('2026-10-20'), runs, coachOn('2026-10-28', lastWeek)).map(value => value.localDate)).toEqual(['2026-10-21', '2026-10-26'])
    // Thursday has its own run, so what was run there was that one.
    const offered = (over: TrainingPlan, there: ActivitySummary[]) => runsFromOtherDays(over, session('2026-10-20'), there, coachOn('2026-10-28', lastWeek)).length
    expect(offered(plan, [run('2026-10-22', 6.5)])).toBe(0)
    // A run already put on the day it was done stays there.
    expect(offered({ ...plan, ranElsewhere: [{ planned: '2026-10-19', ran: '2026-10-20', type: 'Fartlek' }] }, runs)).toBe(0)
    expect(runsFromOtherDays(plan, session('2026-10-20'), runs, coachOn('2026-10-28', [...lastWeek, tick('2026-10-20', 'Fartlek')]))).toEqual([])
  })
})

describe('CatchUpCard', () => {
  const show = (runs: ActivitySummary[], coach: SessionCoach, over: TrainingPlan = plan) => {
    const card = (value: SessionCoach) => <CatchUpCard plan={over} runs={runs} coach={value} units="km" connected onOpenDay={vi.fn()} onOpenRuns={vi.fn()} />
    const view = render(card(coach))
    return { user: userEvent.setup(), update: (value: SessionCoach) => view.rerender(card(value)) }
  }

  it('matches a run with one tap, stays to say so, and takes it back', async () => {
    const recorded = run('2026-10-21', 6.8)
    const match = vi.fn().mockResolvedValue({ ...tick('2026-10-21', 'Fartlek'), version: 'v1' })
    const undoMatch = vi.fn().mockResolvedValue(undefined)
    const { user, update } = show([recorded], coachOn('2026-10-22', lastWeek, { match, undoMatch }))
    expect(screen.getByRole('heading', { name: 'Was this Tuesday’s run?' })).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Yes, that was it' }))
    expect(match).toHaveBeenCalledWith(session('2026-10-20'), recorded)
    update(coachOn('2026-10-22', [...lastWeek, tick('2026-10-21', 'Fartlek')], { match, undoMatch }))
    expect(screen.getByRole('status')).toHaveTextContent('Done. Fartlek is ticked on Wednesday.')
    await user.click(screen.getByRole('button', { name: 'Undo' }))
    expect(undoMatch).toHaveBeenCalledWith('2026-10-21', 'Fartlek', 'v1')
  })

  it('never asks about the same run again after a no, and says why a match failed', async () => {
    const match = vi.fn().mockRejectedValue(new Error('That day already has two runs planned.'))
    const { user } = show([run('2026-10-21', 6.8)], coachOn('2026-10-22', lastWeek, { match }))
    await user.click(screen.getByRole('button', { name: 'Yes, that was it' }))
    expect(screen.getByRole('alert')).toHaveTextContent('That day already has two runs planned.')
    await user.click(screen.getByRole('button', { name: 'No, another run' }))
    expect(screen.queryByRole('region')).toBeNull()
    expect(ask('2026-10-22', [run('2026-10-21', 6.8)])?.kind).not.toBe('match')
  })

  it('moves a missed run to the day the plan offers, or lets it go', async () => {
    const changes = [{ date: '2026-10-23' }]
    const life = {
      preview: vi.fn().mockImplementation((change: { moveTo?: string }) => Promise.resolve({ token: 'token', changes: change.moveTo ? changes : [], moveTargets: ['2026-10-23'] })),
      apply: vi.fn().mockResolvedValue(undefined), restore: vi.fn().mockResolvedValue(undefined),
    }
    const coach = coachOn('2026-10-21', lastWeek, { adjustments: { life } as unknown as SessionCoach['adjustments'] })
    const missed = { ...plan, weeks: plan.weeks.map(week => ({ ...week, sessions: week.sessions.map(value => value.date === '2026-10-20' ? { ...value, type: 'Tempo', title: 'Tempo' } : value) })) } as TrainingPlan
    const { user } = show([], coach, missed)
    await user.click(await screen.findByRole('button', { name: 'Move it to Friday' }))
    expect(life.apply).toHaveBeenCalledWith(expect.objectContaining({ situation: 'MissedRun', date: '2026-10-20', moveTo: '2026-10-23' }), 'token')
    expect(await screen.findByRole('status')).toHaveTextContent('Tempo is now on Friday.')
    await user.click(screen.getByRole('button', { name: 'Undo' }))
    expect(life.restore).toHaveBeenCalledWith(['2026-10-23'])
    await user.click(await screen.findByRole('button', { name: 'Let it go' }))
    expect(coach.save).toHaveBeenCalledWith(expect.objectContaining({ date: '2026-10-20' }), expect.objectContaining({ status: 'Skipped' }))
  })

  it('only offers a move it can take back whole, so not onto or from a day that was changed before', async () => {
    const life = { preview: vi.fn().mockResolvedValue({ token: 'token', changes: [], moveTargets: ['2026-10-22', '2026-10-23'] }), apply: vi.fn(), restore: vi.fn() }
    const coach = coachOn('2026-10-23', [...lastWeek, tick('2026-10-20', 'Fartlek')], { adjustments: { life } as unknown as SessionCoach['adjustments'] })
    const change = { appliedOn: '2026-10-19', originalTitle: 'Easy', originalKm: 3, originalType: 'Easy', easyKm: 3 }
    const changed = (days: { date: string; movedFrom?: string }) => ({ ...plan, adjustments: [{ ...change, ...days }] }) as unknown as TrainingPlan
    const view = render(<CatchUpCard plan={changed({ date: '2026-10-24', movedFrom: '2026-10-22' })} runs={[]} coach={coach} units="km" connected onOpenRuns={vi.fn()} />)
    await screen.findByRole('button', { name: 'Let it go' })
    await waitFor(() => expect(life.preview).toHaveBeenCalled())
    expect(screen.queryByRole('button', { name: /^Move it/ })).toBeNull()
    view.unmount()
    render(<CatchUpCard plan={changed({ date: '2026-10-25' })} runs={[]} coach={coach} units="km" connected onOpenRuns={vi.fn()} />)
    expect(await screen.findByRole('button', { name: 'Move it to Thursday' })).toBeInTheDocument()
  })

  it('takes back only what this card saved', async () => {
    const save = vi.fn().mockResolvedValue({ ...tick('2026-10-22', 'ProgressionRun', { status: 'Skipped' }), version: 'v1' })
    const coach = coachOn('2026-10-23', [...lastWeek, tick('2026-10-20', 'Fartlek')], { save })
    const { user } = show([], coach)
    await user.click(screen.getByRole('button', { name: 'Let it go' }))
    await user.click(await screen.findByRole('button', { name: 'Undo' }))
    expect(coach.remove).toHaveBeenCalledWith(session('2026-10-22'), 'v1')
  })

  it('leaves an answer from another device alone, even when it was read while this one was being given', async () => {
    const answer = vi.fn().mockResolvedValue(undefined)
    const runs = [run('2026-10-20', 6.4)]
    const { user, update } = show(runs, coachOn('2026-10-21', lastWeek, { answer }))
    await user.click(screen.getByText('7'))
    update(coachOn('2026-10-21', [...lastWeek, tick('2026-10-20', 'Fartlek', { note: 'From the laptop' })], { answer }))
    await user.click(screen.getByRole('button', { name: 'Save as planned' }))
    expect(answer).not.toHaveBeenCalled()
    expect(screen.getByRole('status')).toHaveTextContent('You’ve already answered this on another device.')
  })

  it('changes its own answer again, but not once it has been changed elsewhere, nor undoes it then', async () => {
    const mine = tick('2026-10-20', 'Fartlek', { effort: 7, version: 'v1' })
    const answer = vi.fn().mockResolvedValue(mine)
    const { user, update } = show([run('2026-10-20', 6.4)], coachOn('2026-10-21', lastWeek, { answer }))
    await user.click(screen.getByText('7'))
    await user.click(screen.getByRole('button', { name: 'Save as planned' }))
    update(coachOn('2026-10-21', [...lastWeek, mine], { answer }))
    await user.click(await screen.findByRole('button', { name: /^Edit feedback/ }))
    await user.click(screen.getByRole('button', { name: 'Save as planned' }))
    expect(answer).toHaveBeenCalledTimes(2)
    update(coachOn('2026-10-21', [...lastWeek, { ...mine, version: 'v2', distanceKm: 6.5 }], { answer }))
    await user.click(await screen.findByRole('button', { name: /^Edit feedback/ }))
    await user.click(screen.getByRole('button', { name: 'Save as planned' }))
    expect(answer).toHaveBeenCalledTimes(2)
    expect(screen.getByRole('status')).toHaveTextContent('This run has changed since')
  })

  it('leaves a match alone that was rated since, and says so', async () => {
    const changed = new ApiError('This run changed on another device.', 409, {}, 'check_in_changed')
    const coach = coachOn('2026-10-22', lastWeek, { match: vi.fn().mockResolvedValue(tick('2026-10-21', 'Fartlek', { version: 'v1' })), undoMatch: vi.fn().mockRejectedValue(changed) })
    const { user } = show([run('2026-10-21', 6.8)], coach)
    await user.click(screen.getByRole('button', { name: 'Yes, that was it' }))
    await user.click(await screen.findByRole('button', { name: 'Undo' }))
    expect(screen.getByRole('status')).toHaveTextContent('This run has changed since')
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull()
  })

  it('never offers to make up a run on a private plan', async () => {
    const preview = vi.fn()
    show([run('2026-10-18', 6)], coachOn('2026-10-23', [...lastWeek, tick('2026-10-20', 'Fartlek')], { adjustments: { life: { preview } } as unknown as SessionCoach['adjustments'] }), { ...plan, isPrivate: true })
    expect(screen.getByRole('button', { name: 'Let it go' })).toBeInTheDocument()
    expect(preview).not.toHaveBeenCalled()
  })

  it('opens a break that is already over, with the days and the reason filled in', async () => {
    const breaks = { preview: vi.fn(), save: vi.fn(), cancel: vi.fn(), welcomeBack: vi.fn() }
    const { user } = show([], coachOn('2026-10-26', lastWeek, { adjustments: { breaks } as unknown as SessionCoach['adjustments'] }))
    await user.click(screen.getByRole('button', { name: 'Busy' }))
    await user.click(screen.getByRole('button', { name: 'Back' }))
    await user.click(screen.getByRole('button', { name: 'Ill' }))
    expect(screen.getByDisplayValue('2026-10-20')).toBeInTheDocument()
    expect(screen.getByDisplayValue('2026-10-26')).toBeInTheDocument()
  })

  it('says how long a treadmill run without a distance was', () => {
    show([run('2026-10-20', 0, { movingSeconds: 2700 })], coachOn('2026-10-21', lastWeek))
    expect(screen.getByText('Fartlek: you ran for 45:00.')).toBeInTheDocument()
  })

  it('stops asking when another device answered first, with nothing to save over or undo', async () => {
    const changed = new ApiError('This run changed on another device.', 409, {}, 'check_in_changed')
    const answer = vi.fn().mockRejectedValue(changed)
    const { user } = show([run('2026-10-20', 6.4)], coachOn('2026-10-21', lastWeek, { answer }))
    await user.click(screen.getByText('Tick without rating'))
    expect(answer).toHaveBeenCalledOnce()
    expect(screen.getByRole('status')).toHaveTextContent('You’ve already answered this on another device.')
    expect(screen.queryByRole('button')).toBeNull()
  })
})
