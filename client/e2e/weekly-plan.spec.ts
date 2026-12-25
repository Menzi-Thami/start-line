import { expect, test, type Page } from '@playwright/test'
import type { PersonalCoach, PrivateSession, WeeklyProposal } from '../src/lib/types'

const fixture = 'http://127.0.0.1:5176/e2e/fixtures/weekly-plan.html'

// Synthetic plan and week: no runner's data.
const run = (date: string, km: number, title = 'Long run', type = 'LongRun'): PrivateSession => ({
  id: `run-${date}`, date, type, title, targetRpe: 4,
  steps: [{ kind: 'Run', distanceKm: km, durationSeconds: null, zone: 'LongRun', fastestSecondsPerKm: 365, slowestSecondsPerKm: 395, effort: 'easy', times: 1, steps: [] }],
})
const gym = (minutes: number, sets: number, reduced: boolean): PrivateSession => ({
  id: 'gym-sat', date: '2027-01-16', type: 'Strength', title: 'Lower body', targetRpe: reduced ? 5 : 6, steps: [], gym: 'Lower', durationMinutes: minutes, sets, reducedLoad: reduced,
})
const proposal: WeeklyProposal = {
  forWeek: '2027-01-11', source: 'Rules', expiresAfter: '2027-01-17', providerOutcome: 'rules_only',
  rationale: ['Recent running about 48 km a week; longest run in 30 days 24 km.', 'Work pace held in 2 of 2 quality sessions across two weeks.'],
  uncertainty: [],
  goal: { goalSeconds: 13800, estimateFastSeconds: 12823, estimateSlowSeconds: 13617, confidence: 'medium', testPaceSecondsPerKm: 313,
    gaps: ['No 24 km long run with 30 minutes at marathon pace is scheduled before 24 Jan.'] },
  edits: [
    { sessionId: 'run-2027-01-13', before: run('2027-01-13', 8, 'Easy run', 'Easy'), after: run('2027-01-13', 9, 'Easy run', 'Easy'), reason: 'One extra easy kilometre.' },
    { sessionId: 'gym-sat', before: gym(40, 8, false), after: gym(30, 6, true), reason: 'Lighter legs work the day before a bigger long run.' },
    { sessionId: 'run-2027-01-17', before: run('2027-01-17', 24), after: run('2027-01-17', 26), reason: 'Long run from 24 to 26 km, all easy.' },
  ],
  weekKmBefore: 48, weekKmAfter: 51, longRun: 'Easy',
}
const summary = 'Week of 11 Jan: 48 km to 51 km, 2 runs adjusted, 1 gym session lighter.'
const pending = (): PersonalCoach => ({
  latest: {
    weekStart: '2027-01-04', verdict: 'Progress', easeSignals: [], flags: [], wins: ['Intervals: 6 reps within 3 s/km of each other.'],
    signals: { plannedKm: 48, doneKm: 48.4, runsDone: 4, runsPlanned: 4, sleepHours: 7.2, restingHeartRateChange: 0 },
    change: { kind: 'WeeklyPlan', summary }, timeTrial: null,
  },
  changes: [],
  suggestion: { weekStart: '2027-01-04', forWeek: '2027-01-11', kind: 'WeeklyPlan', summary, status: 'Pending', proposal, onWatch: ['run-2027-01-17'] },
  afterRun: { date: '2027-01-10', session: 'Long run', at: '2027-01-10T09:40:00Z', lines: ['Done: Long run.', '24.2 of 24 km.', 'Felt 5/10, on target.'],
    nextWeek: 'Nothing changes yet. Sunday’s review looks at the whole week.' },
})

async function setup(page: Page) {
  let coach = pending()
  let failAccept = true
  const calls: string[] = []
  await page.route('**/api/v1/me/personal-coach**', async route => {
    const path = new URL(route.request().url()).pathname
    calls.push(`${route.request().method()} ${path}`)
    if (path.endsWith('/accept')) {
      if (failAccept) { failAccept = false; return route.fulfill({ status: 409, json: { title: 'Your plan, training or feedback changed since this recommendation. Keep your current plan; the next review will look again.' } }) }
      coach = { ...coach, suggestion: { ...coach.suggestion!, status: 'Accepted' },
        changes: [{ weekStart: '2027-01-04', at: '2027-01-10T20:00:00Z', kind: 'WeeklyPlan', summary, undoable: true, edits: proposal.edits, onWatch: ['run-2027-01-17'] }] }
      return route.fulfill({ json: coach })
    }
    if (path.endsWith('/decline')) { coach = { ...coach, suggestion: { ...coach.suggestion!, status: 'Declined' } }; return route.fulfill({ json: coach }) }
    if (path.endsWith('/undo')) {
      coach = { ...coach, changes: coach.changes.map(c => ({ ...c, undoable: false, undoneAt: '2027-01-10T21:00:00Z', onWatch: [] })) }
      return route.fulfill({ json: coach })
    }
    return route.fulfill({ json: coach })
  })
  return { calls }
}

for (const theme of ['light', 'dark']) {
  test(`weekly recommendation: review, refused accept, retry, undo in ${theme} @phone`, async ({ page }, info) => {
    const { calls } = await setup(page)
    await page.addInitScript(value => localStorage.setItem('taperday:theme', value), theme)
    await page.goto(fixture)
    const card = page.getByRole('region', { name: 'Your coach’s week' })

    await expect(card.getByRole('heading', { name: 'After your run' })).toBeVisible()
    await expect(card).toContainText('Provisional: Sunday’s review decides any change.')
    await expect(card).toContainText(summary)
    await expect(card).toContainText('Race goal 3:50:00')
    await expect(card).toContainText('Worth testing in a controlled workout: 5:13/km. Your goal stays as it is.')
    await card.getByText('What changes (3)').click()
    await expect(card).toContainText('Long run, 24 km → Long run, 26 km')
    await expect(card).toContainText('Lower body, 8 sets, 40 min → Lower body, 6 sets, 30 min, reduced load')
    await expect(card).toContainText('Already on your watch: download it again after accepting.')
    for (const width of [320, 390, 820, 1440]) {
      await page.setViewportSize({ width, height: 900 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${theme} overflow at ${width}px`).toBeLessThanOrEqual(1)
      if (width === 390 || width === 1440) await card.screenshot({ path: info.outputPath(`weekly-plan-${theme}-${width}.png`) })
    }

    await card.getByRole('button', { name: 'Accept changes' }).click()
    await expect(card.getByRole('alert')).toContainText('changed since this recommendation')
    await expect(page.locator('body')).not.toHaveAttribute('data-plan-reloads', /.+/)

    await card.getByRole('button', { name: 'Accept changes' }).click()
    await expect(card).toContainText('Accepted for the week of 11 Jan.')
    await expect(card.getByRole('button', { name: 'Accept changes' })).toHaveCount(0)
    await expect(page.locator('body')).toHaveAttribute('data-plan-reloads', '1')

    await card.getByText('Coach changes in your plan (1)').click()
    await expect(card).toContainText('Your watch still has the old version: download this run again.')
    await card.getByRole('button', { name: 'Undo these changes' }).click()
    await expect(card).toContainText('Undone.')
    await expect(card.getByRole('button', { name: 'Undo these changes' })).toHaveCount(0)
    await expect(page.locator('body')).toHaveAttribute('data-plan-reloads', '2')
    expect(calls.filter(c => c.startsWith('POST'))).toEqual([
      'POST /api/v1/me/personal-coach/suggestions/2027-01-04/accept',
      'POST /api/v1/me/personal-coach/suggestions/2027-01-04/accept',
      'POST /api/v1/me/personal-coach/changes/2027-01-04/undo',
    ])
  })
}

test('keeping the current plan changes nothing @phone', async ({ page }) => {
  const { calls } = await setup(page)
  await page.goto(fixture)
  const card = page.getByRole('region', { name: 'Your coach’s week' })
  await card.getByRole('button', { name: 'Keep current plan' }).click()
  await expect(card).toContainText('You kept your plan as written for the week of 11 Jan.')
  await expect(page.locator('body')).not.toHaveAttribute('data-plan-reloads', /.+/)
  expect(calls.filter(c => c.startsWith('POST'))).toEqual(['POST /api/v1/me/personal-coach/suggestions/2027-01-04/decline'])
})
