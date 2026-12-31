import { accessibility } from './accessibility'
import { expect, test, type Page } from '@playwright/test'
import { privateCoachFixture, privateTrainingFixture } from '../src/test/private-coach-fixture'
import type { PrivateCoachPilot, PrivatePilotChange } from '../src/lib/types'

const fixture = 'http://127.0.0.1:5176/e2e/fixtures/private-coach-pilot.html'

async function setup(page: Page) {
  let data = privateCoachFixture()
  let failClassification = false
  const classifications: unknown[] = []
  let failRead = false
  let failApply = true
  let failConsent = false
  let releaseConsent!: () => void
  const receipts: string[] = []
  let pending: PrivatePilotChange | null = null
  let reviewedPlan = data.plan
  await page.route('**/api/v1/me/private-coach-pilot**', async route => {
    if (route.request().headers().authorization?.includes('synthetic-other')) return route.fulfill({ status: 404, json: { title: 'Pilot unavailable' } })
    const path = new URL(route.request().url()).pathname
    if (path.endsWith('/recording-feedback') && route.request().method() === 'POST') {
      const judgement = route.request().postDataJSON()
      classifications.push(judgement)
      if (failClassification) { failClassification = false; return route.fulfill({ status: 503, json: { title: 'Classification save unavailable' } }) }
      data = { ...data, outlook: { ...privateCoachFixture().outlook, projectionOnly: true }, importedTraining: data.importedTraining && { ...data.importedTraining,
        recordings: data.importedTraining.recordings.map(run => run.activityId === judgement.activityId ? { ...run, used: judgement.hardEffort, trainingOnly: !judgement.hardEffort, effort: judgement.effort, hasFeedback: true, reason: judgement.hardEffort ? 'You confirmed this whole recording as a hard elapsed-time effort.' : 'Training only; excluded from race-time evidence.' } : run) } }
      return route.fulfill({ json: data })
    }
    if (path.includes('/recording-feedback/') && route.request().method() === 'DELETE') {
      data = { ...data, importedTraining: privateTrainingFixture() }
      return route.fulfill({ json: data })
    }
    if (path.endsWith('/assistant-package')) return route.fulfill({ json: {
      resource: 'https://coach.example.test/mcp/coach', context: { planId: data.planId, garminWeeks: [] },
    } })
    if (path.endsWith('/consent')) {
      if (failConsent) {
        failConsent = false
        await new Promise<void>(resolve => { releaseConsent = resolve })
        return route.fulfill({ status: 503, json: { title: 'Permission save unavailable' } })
      }
      data = { ...data, consent: route.request().postDataJSON() }
      return route.fulfill({ json: data })
    }
    if (path.endsWith('/preview')) {
      pending = route.request().postDataJSON()
      const proposed = { ...data.plan, weeks: data.plan.weeks.map(week => ({ ...week, sessions: week.sessions.map(session => session.date === '2026-10-20' ? { ...session, distanceKm: 5.5, detail: 'An easier session.' } : session) })) }
      reviewedPlan = proposed
      return route.fulfill({ json: { token: 'synthetic-reviewed-receipt', expiresAt: '2026-10-18T12:15:00Z', reviewRequired: false, summary: 'Ease the next quality session.', before: data.plan, proposed, reason: pending?.reason ?? '', fromAssistant: false } })
    }
    if (path.endsWith('/apply')) {
      receipts.push(route.request().postDataJSON().token)
      if (failApply) { failApply = false; return route.fulfill({ status: 503, json: { title: 'Temporary save failure. Try again.' } }) }
      data = { ...data, plan: reviewedPlan, revisions: [{ id: 'synthetic-revision', at: '2026-10-18T12:00:00Z', assistant: false, kind: pending?.kind ?? 'EaseWeek', reason: pending?.reason ?? '', undoes: null, dates: ['2026-10-20'] }] }
      return route.fulfill({ json: { applied: true, reviewRequired: false, revisionId: 'synthetic-revision', message: 'Reviewed change saved.', context: data } })
    }
    if (failRead) return route.fulfill({ status: 503, json: { title: 'Temporary outlook failure' } })
    return route.fulfill({ json: data })
  })
  return { classifications, failNextClassification: () => { failClassification = true }, failNextConsent: () => { failConsent = true }, releaseConsent: () => releaseConsent(), failRead: (value: boolean) => { failRead = value }, receipts, replace: (next: PrivateCoachPilot) => { data = next } }
}

for (const theme of ['light', 'dark']) {
  test(`private target preview and time trial by keyboard in ${theme} @phone`, async ({ page }) => {
    await page.setViewportSize({ width: theme === 'light' ? 390 : 1280, height: 900 })
    await page.addInitScript(value => localStorage.setItem('taperday:theme', value), theme)
    const pilot = await setup(page)
    const data = privateCoachFixture()
    data.plan.race = { ...data.plan.race, distanceKm: 42.195, date: '2031-03-01' }
    data.plan.goalTime = '03:59:00'
    data.outlook.goalSeconds = 14340
    data.raceAim = '03:40:00'
    data.timeTrial = { plannedOn: '2026-10-16', date: '2026-10-17', distanceKm: 5, elapsedSeconds: 1500,
      estimatedRaceSeconds: 14100, reach: 'Stretch', fasterPacesHeld: true }
    const week = data.plan.weeks[0]!
    const workout = (pace: number) => {
      const work = { kind: 'Run' as const, zone: 'Tempo' as const, times: 1, distanceKm: 1, durationSeconds: null,
        fastestSecondsPerKm: pace, slowestSecondsPerKm: pace + 5, effort: null, steps: [] }
      return { ...week.sessions[0]!, type: 'Tempo' as const, title: 'Tuesday repeats',
        steps: [{ ...work, kind: 'Repeat' as const, zone: null, times: 3, steps: [work, { ...work, zone: 'Interval' as const }] }] }
    }
    week.sessions = [workout(300)]
    pilot.replace(data)
    await page.route('**/api/v1/me/plans/*/race-aim/preview', route => route.fulfill({ json: {
      plan: { ...data.plan, goalTime: '03:39:59', weeks: [{ ...week, sessions: [workout(295)] }] },
      notes: ['Your easy runs stay the same.'], stamp: 'synthetic',
    } }))
    await page.goto(fixture)
    const result = page.getByRole('region', { name: 'Time trial result' })
    await expect(result).toContainText('3:55:00')
    await expect(result).toContainText('Your time counts')
    await page.getByText('Edit race goal', { exact: true }).first().press('Enter')
    await page.getByRole('button', { name: 'Preview training' }).first().press('Enter')
    const preview = page.getByRole('region', { name: 'Training preview' })
    await expect(preview).toContainText('Tuesday repeats')
    await expect(preview).toContainText('Tempo 5:00')
    await expect(preview).toContainText('Interval 4:55')
    await expect(page.getByRole('button', { name: 'Train for this goal' })).toBeVisible()
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
    const audit = await accessibility(page).include('.training-outlook').analyze()
    expect(audit.violations.map(v => v.id)).toEqual([])
  })
}

test('race aim updates without a reload and survives a fresh session @phone', async ({ page, browser }) => {
  let aim: string | null = null
  const attach = async (client: Page) => {
    const pilot = await setup(client)
    pilot.replace({ ...privateCoachFixture(), raceAim: aim, raceAimVerdict: aim ? 'Stretch' : 'NotAssessed' })
    await client.goto(fixture)
    return client.getByRole('region', { name: 'Your training outlook' })
  }
  await page.route('**/api/v1/me/plans/*/race-aim', async route => {
    aim = route.request().postDataJSON().aim
    await route.fulfill({ json: { aim } })
  })
  const banner = await attach(page)
  await banner.getByText('Set race goal').click()
  await banner.getByLabel('Hours', { exact: true }).selectOption('1')
  await banner.getByLabel('Minutes', { exact: true }).selectOption('6')
  await banner.getByLabel('Seconds', { exact: true }).selectOption('0')
  await banner.getByRole('button', { name: 'Save race goal' }).click()
  await expect(banner).toContainText('Sub 1:06:00 · a stretch right now')
  await expect(banner).toContainText('Training target 1:00:00')
  const other = await browser.newPage({ viewport: { width: 1280, height: 900 } })
  try {
    const second = await attach(other)
    await expect(second).toContainText('Sub 1:06:00 · a stretch right now')
    await expect(second).toContainText('Training target 1:00:00')
  } finally {
    await other.close()
  }
})

for (const theme of ['light', 'dark']) {
  test(`private outlook separates current estimate, range and goal in ${theme} @phone`, async ({ page }, info) => {
    await setup(page)
    await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
    await page.goto(fixture)
    const banner = page.getByRole('region', { name: 'Your training outlook' })
    await expect(banner).toContainText('About 1:07:30')
    await expect(banner).toContainText('Planning range 1:05:00–1:10:00')
    await expect(banner).toContainText('Training target 1:00:00')
    await banner.getByText('Why this outlook').click()
    await expect(banner).toContainText('limited timed evidence')
    for (const width of [320, 390, 820, 1440]) {
      await page.setViewportSize({ width, height: 900 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${theme} overflow at ${width}px`).toBeLessThanOrEqual(1)
      await banner.screenshot({ path: info.outputPath(`private-outlook-${theme}-${width}.png`) })
    }
    await page.getByText('Private coach controls').click()
    await page.getByText('Review a plan change', { exact: true }).click()
    await expect(page.getByRole('combobox', { name: 'Week', exact: true }).locator('option')).toHaveCount(1)
    const weekly = page.getByRole('checkbox', { name: /Allow bounded weekly easing/ })
    const access = page.getByRole('checkbox', { name: /Allow assistant access/ })
    await expect(weekly).toHaveCount(0)
    await expect(page.getByText(/Every change to your paces, sessions or distance needs your acceptance/)).toBeVisible()
    await expect(access).not.toBeChecked()
    await access.check()
    await expect(access).toBeChecked()
    await expect(access).toBeEnabled()
    await page.reload()
    await page.getByText('Private coach controls').click()
    await expect(weekly).toHaveCount(0)
    await access.uncheck()
    await expect(access).not.toBeChecked()
    await expect(access).toBeEnabled()
    await expect(weekly).toHaveCount(0)
    await expect(weekly).toHaveCount(0)
  })
}

test('preview, failed apply and retry preserve the reviewed change receipt @phone', async ({ page }) => {
  const state = await setup(page)
  await page.goto(fixture)
  await page.getByText('Private coach controls').click()
  await page.getByText('Review a plan change', { exact: true }).click()
  await page.getByLabel('Reason', { exact: true }).fill('Heavy legs after the previous session.')
  await page.getByRole('button', { name: 'Preview change', exact: true }).click()
  const preview = page.getByRole('region', { name: 'Plan change preview' })
  await expect(preview).toContainText('An easier session.')
  await page.getByRole('button', { name: 'Apply reviewed change' }).click()
  await expect(page.getByRole('alert')).toContainText('Something went wrong on our side')
  await expect(preview).toBeVisible()
  await page.getByRole('button', { name: 'Apply reviewed change' }).click()
  await expect(page.getByText('Reviewed change saved.', { exact: true })).toBeVisible()
  expect(state.receipts).toEqual(['synthetic-reviewed-receipt', 'synthetic-reviewed-receipt'])
  await expect(preview).toHaveCount(0)
  await page.reload()
  await page.getByText('Private coach controls').click()
  await expect(page.getByRole('button', { name: 'Undo latest coach change' })).toBeVisible()
})

test('failed refresh and account switch never retain another runner’s outlook @phone', async ({ page }) => {
  const state = await setup(page)
  await page.goto(fixture)
  const banner = page.getByRole('region', { name: 'Your training outlook' })
  await expect(banner).toBeVisible()
  state.failRead(true)
  await page.reload()
  await expect(page.getByText('Your training outlook is unavailable.')).toBeVisible()
  await expect(banner).toHaveCount(0)
  state.failRead(false)
  await page.getByRole('button', { name: 'Retry training outlook' }).click()
  await expect(banner).toBeVisible()
  await page.getByRole('button', { name: 'Use another synthetic account' }).click()
  await expect(banner).toHaveCount(0)
  await expect(page.getByText('Private coach controls')).toHaveCount(0)
})

test('permission stays visibly pending, rolls back on failure and saves on retry @phone', async ({ page }) => {
  const state = await setup(page)
  await page.goto(fixture)
  await page.getByText('Private coach controls').click()
  const access = page.getByRole('checkbox', { name: /Allow assistant access/ })
  await expect(page.getByText('Use with ChatGPT')).toHaveCount(0)
  state.failNextConsent()
  const requested = page.waitForRequest(request => new URL(request.url()).pathname.endsWith('/private-coach-pilot/consent'))
  await access.check()
  await requested
  await expect(access).toBeChecked()
  await expect(access).toBeDisabled()
  state.releaseConsent()
  await expect(page.getByRole('alert')).toContainText('Something went wrong on our side')
  await expect(access).not.toBeChecked()
  await expect(access).toBeEnabled()
  await access.check()
  await expect(access).toBeChecked()
  await expect(access).toBeEnabled()
  await expect(page.getByText('Saved. Assistant access is on.', { exact: true })).toBeVisible()
  await page.getByText('Use with ChatGPT').click()
  await page.getByRole('button', { name: 'Check coaching setup' }).click()
  await expect(page.getByText('https://coach.example.test/mcp/coach', { exact: true })).toBeVisible()
  await expect(page.getByText('Garmin weekly summaries available: 0')).toBeVisible()
  const downloaded = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Download coaching snapshot' }).click()
  expect((await downloaded).suggestedFilename()).toBe('taperday-coaching.json')
  await access.uncheck()
  await expect(page.getByText('Use with ChatGPT')).toHaveCount(0)
})

for (const theme of ['light', 'dark']) test(`empty marathon outlook explains the evidence and opens its form in ${theme} @phone`, async ({ page }, info) => {
  const state = await setup(page)
  const data = privateCoachFixture()
  data.benchmarks = []
  data.outlook = { ...data.outlook, status: 'InsufficientEvidence', evidenceCount: 0, centralSeconds: null, lowerSeconds: null, upperSeconds: null,
    evidenceRequirement: 'Use an elapsed-time result of at least 10 km from the last 42 days, at effort 8–10/10. Easy runs and individual interval repetitions do not qualify.' }
  state.replace(data)
  await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
  await page.goto(fixture)
  const banner = page.getByRole('region', { name: 'Your training outlook' })
  await expect(banner).toContainText('No current race-time estimate yet')
  await expect(banner).toContainText('at least 10 km')
  await expect(banner.getByText('Current estimate', { exact: true })).toHaveCount(0)
  for (const width of [320, 390, 820, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
    const audit = await accessibility(page).include('.training-outlook').analyze()
    expect(audit.violations.map(v => v.id)).toEqual([])
    await banner.screenshot({ path: info.outputPath(`empty-outlook-${theme}-${width}.png`) })
  }
  await banner.getByRole('button', { name: 'Add a timed result' }).focus()
  await page.keyboard.press('Enter')
  await expect(page.getByLabel('Date', { exact: true })).toBeFocused()
  expect(state.receipts).toEqual([])
})


for (const theme of ['light', 'dark']) test(`recorded effort review saves judgement through retry and reload in ${theme} @phone`, async ({ page }, info) => {
  const state = await setup(page)
  const data = { ...privateCoachFixture(), importedTraining: privateTrainingFixture() }
  data.outlook = { ...data.outlook, status: 'InsufficientEvidence', evidenceCount: 0, centralSeconds: null, lowerSeconds: null, upperSeconds: null }
  state.replace(data)
  await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
  await page.goto(fixture)
  await page.getByRole('button', { name: 'Review run evidence', exact: true }).focus()
  await page.keyboard.press('Enter')
  await expect(page.getByRole('heading', { name: 'Your available training' })).toBeFocused()
  const evidence = page.locator('.imported-training')
  await expect(evidence).toContainText('Hold intensity for now')
  await expect(evidence).toContainText('This is advice, not an applied change.')
  await expect(evidence.getByRole('link', { name: 'View on Strava' })).toHaveAttribute('href', 'https://www.strava.com/activities/1')
  const effort = evidence.getByLabel('Hard effort (8–10)')
  await expect(effort).toHaveValue('')
  state.failNextClassification()
  await effort.selectOption('9')
  await evidence.getByRole('button', { name: 'Use elapsed time as a hard result' }).click()
  await expect(page.getByRole('alert')).toContainText('Something went wrong on our side')
  await expect(effort).toHaveValue('9')
  await evidence.getByRole('button', { name: 'Use elapsed time as a hard result' }).click()
  await expect(page.getByRole('status')).toContainText('your plan is unchanged')
  await expect(page.getByRole('region', { name: 'Your training outlook' })).toContainText('Provisional speed projection')
  expect(state.classifications).toEqual([{ activityId: 'synthetic-recording', hardEffort: true, effort: 9 }, { activityId: 'synthetic-recording', hardEffort: true, effort: 9 }])
  expect(state.receipts).toEqual([])
  await page.reload()
  await page.getByRole('button', { name: 'Review run evidence', exact: true }).click()
  await expect(evidence).toContainText('Included in projection')
  await evidence.getByText('How this assessment was made', { exact: true }).click()
  for (const width of [320, 390, 820, 1440]) {
    await page.setViewportSize({ width, height: 1000 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
    const audit = await accessibility(page).include('.imported-training').analyze()
    expect(audit.violations.map(v => v.id)).toEqual([])
    await evidence.screenshot({ path: info.outputPath(`imported-training-${theme}-${width}.png`) })
  }
  await evidence.getByRole('button', { name: 'Clear my classification' }).click()
  await expect(effort).toBeVisible()
  expect(state.receipts).toEqual([])
})

test('expired imported projection disappears before a failed refresh and disconnected sources stay honest @phone', async ({ page }) => {
  await page.clock.install({ time: new Date('2026-10-18T12:00:00Z') })
  const state = await setup(page)
  const data = { ...privateCoachFixture(), importedTraining: { ...privateTrainingFixture(), expiresAt: '2026-10-18T12:00:05Z' } }
  state.replace(data)
  await page.goto(fixture)
  await expect(page.getByRole('region', { name: 'Your training outlook' })).toBeVisible()
  state.failRead(true)
  await page.clock.fastForward(5100)
  await expect(page.getByText('Your training outlook is unavailable.')).toBeVisible()
  await expect(page.getByRole('region', { name: 'Your training outlook' })).toHaveCount(0)
  state.failRead(false)
  state.replace({ ...data, importedTraining: { ...data.importedTraining, stravaRuns: 0, runs: 0, recordings: [], expiresAt: null, stravaStatus: 'NotConnected' },
    outlook: { ...data.outlook, status: 'InsufficientEvidence', evidenceCount: 0, lowerSeconds: null, upperSeconds: null, centralSeconds: null } })
  await page.getByRole('button', { name: 'Retry training outlook' }).click()
  await page.getByRole('button', { name: 'Review run evidence', exact: true }).click()
  await expect(page.locator('.imported-training')).toContainText('Connect Strava in Account')
  await expect(page.getByText('Current estimate', { exact: true })).toHaveCount(0)
  expect(state.receipts).toEqual([])
})
