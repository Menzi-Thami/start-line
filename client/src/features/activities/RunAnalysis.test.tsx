import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import type { Activity, RunAnalysis } from '../../lib/types'
import longRunFixture from '../../test/fixtures/activity-long-run.json'
import { shortHalf, shortHalfAnalysis } from '../../test/race-analysis'
import { server } from '../../test/server'
import { ActivityPage } from './ActivityPage'

const auth = { ...accountsOff, enabled: true, sessionReady: true, account: { id: 'synthetic', name: 'QA', email: null }, getToken: () => Promise.resolve('token') }

function open(run: Activity, analysis: RunAnalysis | null, units: 'km' | 'mi' = 'km') {
  server.use(http.get('*/api/v1/me/activities/:id/analysis', () => (analysis ? HttpResponse.json(analysis) : new HttpResponse(null, { status: 404 }))))
  render(<AuthContext.Provider value={auth}><ActivityPage id={run.id} initial={run} units={units} onBack={() => undefined} onDeleted={() => undefined} /></AuthContext.Provider>)
}
const withResult = (result: Partial<NonNullable<NonNullable<RunAnalysis['race']>['result']>>): RunAnalysis => ({
  ...shortHalfAnalysis,
  race: { ...shortHalfAnalysis.race!, result: { id: 'r', planId: 'synthetic-plan', outcome: 'Finished', raceDate: '2026-10-11', finishTime: null, distanceKm: null, activityId: shortHalf.id, note: 'windy',
    goalTime: '01:45:30', versusGoal: null, version: 'v1', createdAt: '2026-10-11T10:00:00Z', updatedAt: '2026-10-11T10:00:00Z', timeKind: 'Unspecified', ...result } },
})

describe('a race, reviewed', () => {
  it('gives the numbers and asks, instead of calling it missed or cut short', async () => {
    open(shortHalf, shortHalfAnalysis)
    const card = await screen.findByRole('region', { name: 'Race review' })
    await within(card).findByText('Did you finish the race?')
    expect(card).toHaveTextContent('96% of 21.1 km, 0.8 km short')
    expect(card).toHaveTextContent('Target 5:00/km, 12 s/km slower')
    expect(card).toHaveTextContent('UnconfirmedTarget 1:45:30')
    expect(card).toHaveTextContent('From 13 km you ran 1:15/km slower: 6:00/km, after 4:45/km up to there.')
    expect(card).toHaveTextContent('Start slower.')
    expect(document.body).not.toHaveTextContent(/target missed|cut short|0 of 1|off plan|heat|hills and/i)
    expect(screen.queryByRole('region', { name: 'How it went' })).not.toBeInTheDocument()
    expect(screen.queryByRole('region', { name: 'Each part of the workout' })).not.toBeInTheDocument()
  })

  it('saves the answer as the race result and reads the race again', async () => {
    const user = userEvent.setup()
    let sent: unknown
    open(shortHalf, shortHalfAnalysis)
    const missed = await screen.findByRole('button', { name: 'I finished but my watch missed some of it' })
    server.use(
      http.put('*/api/v1/me/journey/plans/synthetic-plan/race-result', async ({ request }) => { sent = await request.json(); return HttpResponse.json({}) }),
      http.get('*/api/v1/me/activities/:id/analysis', () => HttpResponse.json(withResult({}))),
    )
    await user.click(missed)
    expect(await screen.findByText(/You finished. Your watch recorded 20.3 km of it/)).toBeInTheDocument()
    // The recording is short, so its clock is never passed off as a finish time.
    expect(sent).toMatchObject({ outcome: 'Finished', finishTime: null, activityId: shortHalf.id, raceDate: '2026-10-11', expectedVersion: null })
  })

  it('takes the official time, keeps the note and checks it is a time', async () => {
    const user = userEvent.setup()
    let sent: unknown
    server.use(http.put('*/api/v1/me/journey/plans/synthetic-plan/race-result', async ({ request }) => { sent = await request.json(); return HttpResponse.json({}) }))
    open(shortHalf, withResult({}))
    const input = await screen.findByLabelText('Your official time')
    await user.type(input, 'fast')
    await user.click(screen.getByRole('button', { name: 'Save time' }))
    expect(screen.getByRole('alert')).toHaveTextContent('like 1:52:30')
    await user.clear(input)
    await user.type(input, '1:51:20')
    await user.click(screen.getByRole('button', { name: 'Save time' }))
    await waitFor(() => expect(sent).toMatchObject({ outcome: 'Finished', finishTime: '01:51:20', timeKind: 'OfficialChip', note: 'windy', expectedVersion: 'v1' }))
  })

  it('shows a failed save and keeps the question', async () => {
    const user = userEvent.setup()
    server.use(http.put('*/api/v1/me/journey/plans/synthetic-plan/race-result', () => HttpResponse.json({ title: 'Changed elsewhere' }, { status: 409 })))
    open(shortHalf, shortHalfAnalysis)
    await user.click(await screen.findByRole('button', { name: 'I stopped early' }))
    expect(await screen.findByRole('alert')).toBeInTheDocument()
    expect(screen.getByText('Did you finish the race?')).toBeInTheDocument()
  })

  it('still shows the recording when the analysis can’t be read', () => {
    open(shortHalf, null)
    const card = screen.getByRole('region', { name: 'Race review' })
    expect(card).toHaveTextContent('0.8 km short')
    // They may have answered already: we just couldn't read it.
    expect(card).not.toHaveTextContent('Unconfirmed')
    expect(screen.queryByText('Did you finish the race?')).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Full analysis' })).not.toBeInTheDocument()
  })

  it('says so when the analysis can’t be read, and tries again', async () => {
    const user = userEvent.setup()
    open(shortHalf, null)
    expect(await screen.findByText(/We couldn’t load the analysis of this run/)).toBeInTheDocument()
    server.use(http.get('*/api/v1/me/activities/:id/analysis', () => HttpResponse.json(shortHalfAnalysis)))
    await user.click(screen.getByRole('button', { name: 'Load the analysis again' }))
    expect(await screen.findByRole('button', { name: 'Full analysis' })).toBeInTheDocument()
    expect(screen.queryByText(/We couldn’t load the analysis/)).not.toBeInTheDocument()
  })

  it('never turns a watch time into a finish time unless the runner says to', async () => {
    const user = userEvent.setup()
    const nearly = { ...shortHalf, distanceKm: 20.9 }
    const reading = (result: Parameters<typeof withResult>[0] | null) => ({ ...shortHalfAnalysis, ...(result ? withResult(result) : {}), race: { ...(result ? withResult(result) : shortHalfAnalysis).race!, coveredShare: 0.9905 } })
    const sent: unknown[] = []
    open(nearly, reading(null))
    const finished = await screen.findByRole('button', { name: 'I finished' })
    expect(screen.getByText(/Your recording is shorter than the planned distance/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'I finished but my watch missed some of it' })).toBeInTheDocument()
    server.use(
      http.put('*/api/v1/me/journey/plans/synthetic-plan/race-result', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json({}) }),
      http.get('*/api/v1/me/activities/:id/analysis', () => HttpResponse.json(reading(sent.length > 1 ? { finishTime: '01:45:50', timeKind: 'RecordedElapsed' } : {}))),
    )
    await user.click(finished)
    expect(await screen.findByText(/Your watch recorded 20.9 km in 1:45:50, stops included. It isn’t your official time./)).toBeInTheDocument()
    expect(sent[0]).toMatchObject({ outcome: 'Finished', finishTime: null })

    await user.click(screen.getByRole('button', { name: 'Use 1:45:50 for now' }))
    expect(await screen.findByText('Watch time, not official')).toBeInTheDocument()
    expect(sent[1]).toMatchObject({ outcome: 'Finished', finishTime: '01:45:50', timeKind: 'RecordedElapsed' })
    // The official time can still replace it, and it isn't measured against the goal.
    expect(screen.getByLabelText('Your official time')).toBeInTheDocument()
    expect(screen.queryByText(/your 1:45:30 goal/)).not.toBeInTheDocument()
  })
})

describe('the full analysis', () => {
  it('keeps what was seen, what might explain it and what can’t be known apart', async () => {
    const user = userEvent.setup()
    open(shortHalf, shortHalfAnalysis)
    await user.click(await screen.findByRole('button', { name: 'Full analysis' }))
    const full = screen.getByRole('region', { name: 'Full analysis' })
    expect(full).toHaveTextContent('What the recording shows')
    expect(full).toHaveTextContent('Your first 5 km was 15 s/km quicker than target, and you slowed later.')
    expect(full).toHaveTextContent('(166 bpm, then 165)')
    expect(full).toHaveTextContent('They don’t prove a reason.')
    expect(full).toHaveTextContent('What we can’t tell')
    expect(full).toHaveTextContent('There’s no recent race or time trial to judge it by.')
    expect(full).toHaveTextContent('there are no weeks left in it to change')
    // Race day has no check-in, so nothing sends the runner to one.
    expect(full).not.toHaveTextContent(/check in on this run|haven’t checked in/i)
    const rows = within(full).getAllByRole('row', { hidden: true }).map(row => row.textContent)
    expect(rows[1]).toBe('0–54:4516615 s/km quicker')
    expect(rows.at(-1)).toBe('20–20.36:001661:00/km slower')
  })

  it.each([
    [{ kind: 'EvenPace', tone: 'Good', value: null }, [], 'You held an even pace from start to finish.'],
    [{ kind: 'PaceVaried', tone: 'Neutral', value: 40 }, [], 'Your pace went up and down, by up to 40 s/km'],
    [{ kind: 'QuickerThanTarget', tone: 'Good', value: 60 }, [], 'Your average pace was 1:00/km quicker than your target.'],
    [null, ['PaceChange'], 'There aren’t enough full kilometres recorded to compare.'],
  ] as const)('keeps even, uneven, quick and unknown pacing apart (%o)', async (fact, unknowns, words) => {
    const run = longRunFixture as Activity
    open(run, { ...shortHalfAnalysis, activityId: run.id, race: null, impact: { kind: 'NoPlan' },
      analysis: { ...shortHalfAnalysis.analysis, purpose: 'LongRun', hasTarget: false, causes: [], unknowns: [...unknowns], goal: null, facts: fact ? [fact] : [], shift: null, focus: ['KeepGoing'] } })
    await userEvent.click(await screen.findByRole('button', { name: 'Full analysis' }))
    const full = screen.getByRole('region', { name: 'Full analysis' })
    expect(full).toHaveTextContent(words)
    expect(full.textContent?.includes('even pace')).toBe(fact?.kind === 'EvenPace')
    expect(full).toHaveTextContent('Nothing here needs explaining.')
  })

  it.each([
    [{ kind: 'NothingChanged', countsInReview: true }, 'No change to your plan is linked to this run. It counts in your next weekly review'],
    [{ kind: 'NothingChanged', countsInReview: false }, 'No change to your plan is linked to this run.'],
    [{ kind: 'Applied', weekStart: '2026-10-12', reasons: ['RanAsPlanned'] }, 'The review looks at the whole week, not one run. It said: “Last week went to plan.”'],
  ] as const)('only claims a plan change that was accepted (%o)', async (impact, words) => {
    const run = longRunFixture as Activity
    open(run, { ...shortHalfAnalysis, activityId: run.id, race: null, impact: impact as RunAnalysis['impact'],
      analysis: { ...shortHalfAnalysis.analysis, purpose: 'LongRun', hasTarget: false, causes: [], unknowns: [], goal: null, facts: [{ kind: 'EvenPace', tone: 'Good', value: null }], shift: null, focus: ['KeepGoing'] },
      feedback: { status: 'Done', effort: 4, pain: 'None', painArea: null, soreness: 'Mild', ill: false, cramps: false, note: null } })
    await userEvent.click(await screen.findByRole('button', { name: 'Full analysis' }))
    const full = screen.getByRole('region', { name: 'Full analysis' })
    expect(full).toHaveTextContent(words)
    expect(full).toHaveTextContent('Nothing here needs explaining.')
    expect(full).toHaveTextContent('You rated it 4/10, mildly sore legs.')
    expect(full).not.toHaveTextContent('Was your race target realistic?')
  })
})

it('shows trial evidence instead of interval detection and an empty rating', async () => {
  const source = longRunFixture as Activity
  const run: Activity = {
    ...source, bestEfforts: [], plan: { ...source.plan!, sessionType: 'Tempo', title: '5 km time trial' },
    detected: { type: 'Intervals', workParts: 5, workKm: 4.8, workPaceSecondsPerKm: 303, fitsPlan: false },
    rating: { level: 'NotRated', checks: [] },
  }
  open(run, { ...shortHalfAnalysis, activityId: run.id, race: null,
    analysis: { ...shortHalfAnalysis.analysis, purpose: 'Threshold', causes: [], focus: ['KeepGoing'] } })
  expect(screen.getByRole('region', { name: 'Time trial review' })).toHaveTextContent('4.8 km at 5:03/km')
  await userEvent.setup().click(await screen.findByRole('button', { name: 'Full analysis' }))
  expect(screen.queryByText(/Looks like intervals|enough detail to rate|Nothing here needs explaining|Nothing to fix/)).not.toBeInTheDocument()
})

it('puts the trial’s rating under its review, with one next step between them', async () => {
  const source = longRunFixture as Activity
  const run: Activity = {
    ...source, plan: { ...source.plan!, sessionType: 'Tempo', title: '5 km time trial' },
    bestEfforts: [{ distanceMetres: 5000, seconds: 1500, previousBestSeconds: null } as Activity['bestEfforts'][number]],
    sessionAssessment: { purpose: 'Threshold', completion: 'PlannedVolumeRecorded', execution: 'WithinGuide', confidence: 'Estimated', alignment: 'Inferred',
      observedPaceSecondsPerKm: 300, guideFastestSecondsPerKm: 290, guideSlowestSecondsPerKm: 310, stages: [] },
    rating: { level: 'NailedIt', checks: [{ kind: 'Pace', result: 'Good', observed: 300, from: 290, to: 310, parts: 1, partsGood: 1 }] },
  }
  open(run, null)
  expect(screen.getByRole('region', { name: 'Time trial review' })).toHaveTextContent('25:00')
  const rating = screen.getByRole('region', { name: 'How it went' })
  expect(rating).toHaveTextContent('Nailed it')
  expect(rating).toHaveTextContent('5:00/km, on target')
  expect(rating).not.toHaveTextContent('Why it matters')
  await userEvent.setup().click(within(rating).getByText('How this is worked out'))
  expect(rating).toHaveTextContent('wherever in the recording you ran it')
  expect(rating).not.toHaveTextContent('estimated from recording start')
})
