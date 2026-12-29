import { expect, test, type Page } from '@playwright/test'
import { readFileSync } from 'node:fs'
import AxeBuilder from '@axe-core/playwright'

const baseActivity = JSON.parse(readFileSync(new URL('../src/test/fixtures/activity-long-run.json', import.meta.url), 'utf8'))

const fixture = 'http://127.0.0.1:5176/e2e/fixtures/session-purpose-scoring.html'
type Scenario = 'easy-strides' | 'easy-slow' | 'tempo-repeats' | 'intervals' | 'hills' | 'progression' | 'race' | 'partial' | 'missing' | 'legacy'
type Purpose = 'Main' | 'Work' | 'Stride' | 'Recovery' | 'Unknown'

function stage(number: number, kind: 'Run' | 'Recover', seconds: number, pace: number, metres: number | null = null) {
  return { number, kind, plannedMetres: metres, plannedSeconds: metres == null ? seconds : null,
    recordedMetres: metres ?? seconds * 1000 / pace, movingSeconds: seconds, elapsedSeconds: seconds,
    coverage: 1, paceSecondsPerKm: pace, fastestSecondsPerKm: kind === 'Run' ? 250 : 440,
    slowestSecondsPerKm: kind === 'Run' ? 280 : 480, inTargetShare: 0 }
}

/** The rating the API returns for each constructed run, with its evidence. */
function ratingOf(scenario: Scenario) {
  const distance = { kind: 'Distance', result: scenario === 'partial' ? 'Watch' : 'Good', observed: scenario === 'partial' ? 2.5 : 5, from: null, to: 5 }
  const easy = (observed: number) => ({ kind: 'Pace', result: 'Good', observed, from: 420, to: null, parts: 1, partsGood: 1 })
  if (scenario === 'easy-strides') return { level: 'NailedIt', checks: [distance, easy(438), { kind: 'HeartRate', result: 'Good', observed: 138, from: null, to: 150 }] }
  if (scenario === 'easy-slow') return { level: 'NailedIt', checks: [distance, easy(520)] }
  if (scenario === 'tempo-repeats') return { level: 'GoodRun', checks: [distance, { kind: 'Pace', result: 'Watch', observed: null, from: null, to: null, parts: 3, partsGood: 1 }] }
  if (scenario === 'partial') return { level: 'OffPlan', checks: [distance, easy(480)] }
  return { level: 'NotRated', checks: scenario === 'missing' || scenario === 'race' ? [] : [distance] }
}

/** Constructed measurements reproduce the failure shape, without importing any real runner's recording or identity. */
function activity(scenario: Scenario) {
  const first = { ...stage(1, 'Run', 3.7 * 438, 438, 3700), fastestSecondsPerKm: 420, slowestSecondsPerKm: 470, inTargetShare: .9 }
  const stages = scenario === 'easy-strides'
    ? [first, ...Array.from({ length: 6 }, (_, index) => [
      stage(2 + index * 2, 'Run', 20, [225, 259, 313, 253, 365, 387][index]!),
      stage(3 + index * 2, 'Recover', 60, [449, 542, 539, 318, 344, 633][index]!),
    ]).flat()]
    : scenario === 'tempo-repeats'
      ? [342, 380, 308].flatMap((pace, index) => [
        { ...stage(1 + index * 2, 'Run', 480, pace), fastestSecondsPerKm: 335, slowestSecondsPerKm: 350 },
        stage(2 + index * 2, 'Recover', 90, 600),
      ])
    : scenario === 'missing' ? [] : scenario === 'intervals'
      ? [stage(1, 'Run', 300, 260, 1000), stage(2, 'Recover', 90, 550), stage(3, 'Run', 300, 350, 1000)]
      : [stage(1, 'Run', 2400, scenario === 'easy-slow' ? 520 : 480, 5000)]
  const purposes = { 'easy-strides': 'EasyWithStrides', 'easy-slow': 'Easy', 'tempo-repeats': 'Threshold', intervals: 'Intervals', hills: 'Hills', progression: 'Progression', race: 'Race', partial: 'LongRun', missing: 'Unstructured', legacy: 'EasyWithStrides' }
  const titles = { 'easy-strides': 'Easy run + strides', 'easy-slow': 'Easy run', 'tempo-repeats': 'Tempo repeats', intervals: 'Interval session', hills: 'Hill repetitions', progression: 'Progression run', race: 'Test race', partial: 'Long run', missing: 'Run', legacy: 'Easy run + strides' }
  const sessionTypes = { 'easy-strides': 'EasyWithStrides', 'easy-slow': 'Easy', 'tempo-repeats': 'Tempo', intervals: 'Intervals', hills: 'Hills', progression: 'ProgressionRun', race: 'Race', partial: 'LongRun', missing: 'Easy', legacy: 'EasyWithStrides' }
  const inferred = ['easy-strides', 'tempo-repeats', 'intervals', 'hills', 'progression'].includes(scenario)
  const assessment = {
    purpose: purposes[scenario],
    completion: scenario === 'missing' ? 'Unknown' : scenario === 'partial' ? 'ShorterThanPlanned' : 'PlannedVolumeRecorded',
    execution: ['easy-strides', 'easy-slow'].includes(scenario) ? 'WithinGuide' : ['hills', 'tempo-repeats'].includes(scenario) ? 'NeedsRunnerCheck' : 'NotAssessed',
    confidence: scenario === 'missing' ? 'Unknown' : inferred ? 'Estimated' : 'Recorded',
    alignment: scenario === 'missing' ? 'Unavailable' : inferred ? 'Inferred' : 'WholeRecording',
    observedPaceSecondsPerKm: scenario === 'easy-strides' ? 438 : null,
    guideFastestSecondsPerKm: scenario === 'easy-strides' ? 420 : null,
    guideSlowestSecondsPerKm: null,
    stages: stages.map(part => {
      const purpose: Purpose = part.kind === 'Recover' ? 'Recovery' : part.plannedSeconds === 20 ? 'Stride' : ['intervals', 'tempo-repeats'].includes(scenario) ? 'Work' : 'Main'
      if (scenario === 'tempo-repeats') {
        const observation = purpose === 'Work' ? ['WithinGuide', 'SlowerThanGuide', 'FasterThanGuide'][(part.number - 1) / 2]! : 'NotPaceAssessed'
        return { number: part.number, purpose, observation, confidence: 'Estimated', limit: purpose === 'Work' ? 'None' : 'SupportingPart' }
      }
      return { number: part.number, purpose, observation: scenario === 'easy-strides' && purpose === 'Main' ? 'WithinGuide' : 'NotPaceAssessed', confidence: inferred ? 'Estimated' : 'Recorded' }
    }),
  }
  return { ...baseActivity, id: 'synthetic-assessed-run', localDate: '2026-10-14', startedAt: '2026-10-14T06:00:00Z',
    distanceKm: scenario === 'partial' ? 2.5 : 5, movingSeconds: 2160, elapsedSeconds: 2200, paceSecondsPerKm: 432,
    elevationGainMetres: null, averageHeartRate: null, maxHeartRate: null, calories: null, heartRate: null, bestEfforts: [], splits: [], shoe: null,
    plan: scenario === 'missing' ? null : { ...baseActivity.plan, title: titles[scenario], sessionType: sessionTypes[scenario],
      plannedKm: 5, actualKm: scenario === 'partial' ? 2.5 : 5, actualPaceSecondsPerKm: 432,
      distanceDifferenceKm: scenario === 'partial' ? -2.5 : 0, pace: 'NoTarget', judged: 'WholeRun', goalPaceSecondsPerKm: null },
    source: { kind: 'Strava', recordedOnGarmin: true, cachedUntil: '2026-10-21T08:00:00Z', fetchedAt: '2026-10-14T07:00:00Z', addedAt: '2026-10-14T07:00:00Z', viewUrl: null },
    workoutExecution: stages.length ? { stages } : null,
    ...(scenario === 'legacy' ? {} : { sessionAssessment: assessment, rating: ratingOf(scenario) }),
  }
}

const explain = (page: Page) => page.getByText('How this is worked out', { exact: true }).click()

async function setup(page: Page, scenario: Scenario) {
  const run = activity(scenario)
  let fail = false
  const requests: string[] = []
  let releaseOther!: () => void
  const otherResponse = new Promise<void>(resolve => { releaseOther = resolve })
  await page.clock.install({ time: new Date('2026-10-14T08:00:00Z') })
  await page.route('**/api/v1/**', async route => {
    const request = route.request()
    if (new URL(request.url()).pathname === '/api/v1/me/activities/synthetic-assessed-run') {
      const owner = request.headers().authorization ?? ''
      requests.push(owner)
      if (owner.includes('synthetic-other-owner')) {
        await otherResponse
        return route.fulfill({ status: 404, json: { title: 'Run not found' } })
      }
      if (fail) return route.fulfill({ status: 503, json: { title: 'Recording temporarily unavailable' } })
      return route.fulfill({ json: run })
    }
    return route.fulfill({ json: [] })
  })
  return { fail: (value: boolean) => { fail = value }, requests, releaseOther }
}

for (const theme of ['light', 'dark'] as const) {
  test(`easy + strides has purpose-specific feedback across reload and viewport changes (${theme}) @phone`, async ({ page }, info) => {
    await setup(page, 'easy-strides')
    await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
    await page.goto(fixture)
    const assessment = page.getByRole('region', { name: 'How it went', exact: true })
    const parts = page.getByRole('region', { name: 'Each part of the workout', exact: true })
    await expect(assessment).toBeVisible()
    await expect(assessment.getByText('Nailed it', { exact: true })).toBeVisible()
    await expect(assessment).toContainText('Kept easy, exactly as it should be.')
    await expect(assessment).toContainText('138 on average, within your easy limit of 150.')
    await explain(page)
    for (const label of ['Completion', 'Execution', 'Confidence']) await expect(assessment.getByText(label, { exact: true })).toBeVisible()
    await expect(assessment).toContainText('Planned volume recorded')
    await expect(assessment).toContainText('Within the pace guide')
    await expect(assessment).toContainText('Estimated')
    await expect(parts.getByText('Stride', { exact: true })).toHaveCount(6)
    await expect(parts.getByText('Recovery', { exact: true })).toHaveCount(6)
    await expect(parts.getByText('Relaxed effort', { exact: true })).toHaveCount(6)
    await expect(parts.getByText('Walk or jog', { exact: true })).toHaveCount(6)
    await expect(parts.locator('.workout-pace-window')).toHaveCount(0)
    await expect(page.getByText(/Target missed|Too slow|Too fast|on target pace|parts done/, { exact: false })).toHaveCount(0)
    const drillRows = parts.locator('.workout-stage').filter({ has: page.getByText(/^(Stride|Recovery)$/) })
    await expect(drillRows.locator('.pace-gauge')).toHaveCount(0)
    await page.reload()
    await expect(assessment).toContainText('Within the pace guide')
    for (const width of [320, 390, 820, 1440]) {
      await page.setViewportSize({ width, height: 900 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${theme} overflow at ${width}px`).toBeLessThanOrEqual(1)
      await assessment.screenshot({ path: info.outputPath(`run-rating-${theme}-${width}.png`) })
      expect((await new AxeBuilder({ page }).include('.run-rating').analyze()).violations).toEqual([])
    }
  })
}

for (const theme of ['light', 'dark'] as const) {
  test(`timed tempo repeats show each rep's guide and estimated comparison (${theme}) @phone`, async ({ page }, info) => {
    await setup(page, 'tempo-repeats')
    await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
    await page.goto(fixture)
    const assessment = page.getByRole('region', { name: 'How it went', exact: true })
    const parts = page.getByRole('region', { name: 'Each part of the workout', exact: true })
    await expect(assessment.getByText('Good run', { exact: true })).toBeVisible()
    await expect(assessment).toContainText('1 of 3 parts on pace.')
    await expect(assessment).toContainText('Check how it felt')
    await expect(assessment).toContainText('Estimated')
    await expect(parts.getByText('5:35–5:50/km', { exact: true })).toHaveCount(3)
    await expect(parts.getByRole('img', { name: /Estimated window pace/ })).toHaveCount(3)
    for (const label of ['On pace', 'Slower than planned', 'Faster than planned']) await expect(parts.getByText(label, { exact: true })).toHaveCount(1)
    await expect(parts.getByText('Walk or jog', { exact: true })).toHaveCount(3)
    await expect(page.getByText(/Target missed|Too slow|Too fast|Workout hit/, { exact: false })).toHaveCount(0)
    await page.reload()
    await expect(parts.getByText('On pace', { exact: true })).toBeVisible()
    for (const width of [320, 390, 820, 1440]) {
      await page.setViewportSize({ width, height: 900 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${theme} overflow at ${width}px`).toBeLessThanOrEqual(1)
      await parts.screenshot({ path: info.outputPath(`tempo-repeats-${theme}-${width}.png`) })
      expect((await new AxeBuilder({ page }).include('.workout-stages').analyze()).violations).toEqual([])
    }
  })
}

test('tempo repeat guides convert to miles without changing their meaning @phone', async ({ page }) => {
  await setup(page, 'tempo-repeats')
  await page.goto(`${fixture}?units=mi`)
  const parts = page.getByRole('region', { name: 'Each part of the workout', exact: true })
  await expect(parts.getByText('8:59–9:23/mi', { exact: true })).toHaveCount(3)
  await expect(parts.getByRole('img', { name: /Estimated window pace.*\/mi/ })).toHaveCount(3)
})

test('easy pace and measured distance stay useful in miles without judging recovery pace @phone', async ({ page }) => {
  await setup(page, 'easy-strides')
  await page.goto(`${fixture}?units=mi`)
  const parts = page.getByRole('region', { name: 'Each part of the workout', exact: true })
  await expect(parts).toContainText('2.3 mi')
  await expect(parts).toContainText('/mi')
  await expect(parts.getByText('Relaxed effort', { exact: true })).toHaveCount(6)
    await expect(parts.getByText('Walk or jog', { exact: true })).toHaveCount(6)
    await expect(parts.locator('.workout-pace-window')).toHaveCount(0)
  await expect(page.getByRole('region', { name: 'Run summary' })).toContainText('3.1 mi')
})

for (const scenario of ['easy-slow', 'intervals', 'hills', 'progression', 'partial', 'missing'] as const) {
  test(`${scenario} keeps completion, execution and confidence separate @phone`, async ({ page }) => {
    await setup(page, scenario)
    await page.goto(fixture)
    const assessment = page.getByRole('region', { name: 'How it went', exact: true })
    await expect(assessment).toBeVisible()
    const words = { 'easy-slow': 'Nailed it', partial: 'Off plan', missing: 'An extra run', hills: 'Hills go by effort', intervals: 'enough detail', progression: 'enough detail' }
    await expect(assessment).toContainText(words[scenario])
    if (scenario === 'missing') return
    await explain(page)
    for (const label of ['Completion', 'Execution', 'Confidence']) await expect(assessment.getByText(label, { exact: true })).toBeVisible()
    await expect(assessment).toContainText(scenario === 'partial' ? 'Less than planned' : 'Planned volume recorded')
    await expect(assessment).toContainText(scenario === 'easy-slow' ? 'Within the pace guide' : scenario === 'hills' ? 'Check how it felt' : 'Not assessed')
    await expect(assessment).toContainText(['intervals', 'hills', 'progression'].includes(scenario) ? 'Estimated' : 'Recorded')
    await expect(page.getByText(/Target missed|Too slow|Too fast/, { exact: false })).toHaveCount(0)
  })
}

test('a race is reviewed, never rated or marked against a workout @phone', async ({ page }) => {
  await setup(page, 'race')
  await page.goto(fixture)
  const review = page.getByRole('region', { name: 'Race review', exact: true })
  await expect(review).toContainText('100% of 5 km')
  await expect(review).toContainText('Unconfirmed')
  await expect(page.getByRole('region', { name: 'How it went', exact: true })).toHaveCount(0)
  await expect(page.getByText(/Target missed|Off plan|Too slow|Too fast|Cut short/)).toHaveCount(0)
})

test('failed reload and account switch never turn unavailable assessment into a green result @phone', async ({ page }) => {
  const state = await setup(page, 'easy-strides')
  await page.goto(fixture)
  const assessment = page.getByRole('region', { name: 'How it went', exact: true })
  await expect(assessment).toBeVisible()
  state.fail(true)
  await page.reload()
  await expect(page.getByRole('alert')).toContainText('We couldn’t load that run')
  await expect(assessment).toHaveCount(0)
  state.fail(false)
  await page.getByRole('button', { name: 'Try again', exact: true }).click()
  await expect(assessment).toContainText('Within the pace guide')
  await page.getByRole('button', { name: 'Use another synthetic account' }).click()
  await expect(assessment).toHaveCount(0)
  state.releaseOther()
  await expect(page.getByRole('alert')).toContainText('We couldn’t load that run')
  await expect(assessment).toHaveCount(0)
  expect(state.requests.some(owner => owner.includes('synthetic-other-owner'))).toBe(true)
})

test('a legacy recording cannot resurrect the old universal workout verdict @phone', async ({ page }) => {
  await setup(page, 'legacy')
  await page.goto(fixture)
  await expect(page.getByRole('region', { name: 'Run summary' })).toBeVisible()
  await expect(page.getByText(/Target missed|Workout hit|Mostly on target|on target pace/, { exact: false })).toHaveCount(0)
})
