import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import type { Activity, RunRating, SessionAssessment } from '../../lib/types'
import longRunFixture from '../../test/fixtures/activity-long-run.json'
import { RunRatingCard } from './RunRatingCard'

const base = longRunFixture as Activity
const assessment = (patch: Partial<SessionAssessment> = {}): SessionAssessment => ({
  purpose: 'Easy', completion: 'PlannedVolumeRecorded', execution: 'WithinGuide', confidence: 'Estimated', alignment: 'WholeRecording',
  observedPaceSecondsPerKm: 551, guideFastestSecondsPerKm: 465, guideSlowestSecondsPerKm: null, stages: [], ...patch,
})
const distance = { kind: 'Distance', result: 'Good', observed: 4, from: null, to: 4 } as const
const easyPace = { kind: 'Pace', result: 'Good', observed: 551, from: 465, to: null, parts: 1, partsGood: 1 } as const
const heart = { kind: 'HeartRate', result: 'Good', observed: 132, from: null, to: 150 } as const
const card = (rating: RunRating | null, scored: SessionAssessment | null = assessment(), run: Partial<Activity> = {}, units: 'km' | 'mi' = 'km') => {
  render(<RunRatingCard run={{ ...base, ...run, rating }} assessment={scored} units={units} />)
  return screen.getByRole('region', { name: 'How it went' })
}

describe('how a run went', () => {
  it('tells an easy runner they kept it easy, with the evidence and why it matters', () => {
    const region = card({ level: 'NailedIt', checks: [distance, easyPace, heart] })
    expect(region).toHaveTextContent('Nailed it')
    expect(region).toHaveTextContent('Kept easy, exactly as it should be.')
    expect(region).toHaveTextContent('4 km, as planned.')
    expect(region).toHaveTextContent('9:11/km, relaxed. Easy is 7:45/km or slower.')
    expect(region).toHaveTextContent('132 on average, within your easy limit of 150.')
    expect(within(region).getAllByRole('img', { name: 'Good' })).toHaveLength(3)
    expect(region).toHaveTextContent('leave you fresh for the hard days')
  })

  it('says what gave a too-hard easy run away and what to do next time', () => {
    const region = card({ level: 'OffPlan', checks: [distance, { ...easyPace, result: 'Watch', observed: 360, partsGood: 0 }, { ...heart, result: 'Watch', observed: 168 }] })
    expect(region).toHaveTextContent('Off plan')
    expect(region).toHaveTextContent('6:00/km is quicker than easy. Keep it at 7:45/km or slower.')
    expect(region).toHaveTextContent('168 on average, over your easy limit of 150.')
    expect(region).toHaveTextContent('Next time Start slower next time')
    expect(region).not.toHaveTextContent(/failed|missed/i)
  })

  it('counts the parts of a session on pace, and points at the finish of a long run', () => {
    const pace = { kind: 'Pace', result: 'Watch', observed: null, from: null, to: null, parts: 3, partsGood: 2 } as const
    const region = card({ level: 'GoodRun', checks: [distance, pace] }, assessment({ purpose: 'LongRun', execution: 'NeedsRunnerCheck' }))
    expect(region).toHaveTextContent('2 of 3 parts on pace.')
    expect(region).toHaveTextContent('Start the easy part slower, so there’s more left for the faster part.')
  })

  it.each([
    ['Tempo', 'Watch', 'GoodRun', '4:20/km, quicker than the 4:45–5:00/km planned.', 'Hold back a little next time.'],
    ['5 km time trial', 'Good', 'NailedIt', '4:20/km, quicker than the 4:45–5:00/km target.', 'A proper test, on target or better.'],
  ] as const)('reads a quick %s for what it was', (title, result, level, line, words) => {
    const pace = { kind: 'Pace', result, observed: 260, from: 285, to: 300, parts: 1, partsGood: result === 'Good' ? 1 : 0 } as const
    const region = card({ level, checks: [distance, pace] }, assessment({ purpose: 'Threshold' }), { plan: { ...base.plan!, title } })
    expect(region).toHaveTextContent(line)
    expect(region).toHaveTextContent(words)
  })

  it('converts the evidence to miles', () => {
    expect(card({ level: 'NailedIt', checks: [distance, easyPace] }, assessment(), {}, 'mi')).toHaveTextContent('Easy is 12:28/mi or slower.')
  })

  it.each([
    ['Race', 'Races aren’t rated. Your result says it all.'],
    ['Hills', 'Hills go by effort, not pace, so only you can judge this one.'],
    ['Intervals', 'This recording doesn’t have enough detail to rate the run.'],
  ] as const)('explains why a %s has no rating instead of marking it down', (purpose, words) => {
    const region = card({ level: 'NotRated', checks: [] }, assessment({ purpose, execution: 'NotAssessed' }))
    expect(region).toHaveTextContent(words)
    expect(region.querySelector('.run-rating-level')).toBeNull()
    expect(region).not.toHaveTextContent('Next time')
  })

  it('never shows a rating without a current assessment, or for an extra run', () => {
    const { unmount } = render(<RunRatingCard run={{ ...base, rating: { level: 'NailedIt', checks: [distance] } }} assessment={null} units="km" />)
    expect(screen.queryByText('Nailed it')).not.toBeInTheDocument()
    expect(screen.queryByText(/as planned/)).not.toBeInTheDocument()
    unmount()
    expect(card({ level: 'NotRated', checks: [] }, assessment({ purpose: 'Unstructured' }), { plan: null })).toHaveTextContent('An extra run, so there’s no plan to rate it against.')
  })

  it('offers the heart rate check when no max heart rate is set', async () => {
    const open = vi.fn()
    render(<RunRatingCard run={{ ...base, heartRate: { maxHeartRateSetting: null, zones: null }, rating: { level: 'NailedIt', checks: [distance, easyPace] } }}
      assessment={assessment()} units="km" onOpenAccount={open} />)
    await userEvent.click(screen.getByRole('button', { name: 'in Account' }))
    expect(open).toHaveBeenCalledOnce()
  })

  it('keeps how it was worked out, with its uncertainty, one tap away', async () => {
    card({ level: 'NotRated', checks: [] }, assessment({ purpose: 'Race', completion: 'PlannedVolumeRecorded', execution: 'NotAssessed', confidence: 'Unknown' }))
    await userEvent.click(screen.getByText('How this is worked out'))
    for (const words of ['Planned volume recorded', 'Not assessed', 'Not enough data']) expect(screen.getByText(words)).toBeVisible()
    expect(screen.getByText(/does not establish an official finish result/)).toBeVisible()
  })
})
