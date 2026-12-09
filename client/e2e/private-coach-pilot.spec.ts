import { expect, test, type Page } from '@playwright/test'
import { privateCoachFixture } from '../src/test/private-coach-fixture'
import type { PrivateCoachPilot, PrivatePilotChange } from '../src/lib/types'

const fixture = 'http://127.0.0.1:5176/e2e/fixtures/private-coach-pilot.html'

async function setup(page: Page) {
  let data = privateCoachFixture()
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
  return { failNextConsent: () => { failConsent = true }, releaseConsent: () => releaseConsent(), failRead: (value: boolean) => { failRead = value }, receipts, replace: (next: PrivateCoachPilot) => { data = next } }
}

for (const theme of ['light', 'dark']) {
  test(`private outlook separates current estimate, range and goal in ${theme} @phone`, async ({ page }, info) => {
    await setup(page)
    await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
    await page.goto(fixture)
    const banner = page.getByRole('region', { name: 'Your training outlook' })
    await expect(banner).toContainText('About 1:07:30')
    await expect(banner).toContainText('Planning range 1:05:00–1:10:00')
    await expect(banner).toContainText('Goal 1:00:00')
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
    const weekly = page.getByRole('checkbox', { name: /Allow automatic reviews/ })
    const access = page.getByRole('checkbox', { name: /Allow assistant access/ })
    const writes = page.getByRole('checkbox', { name: /Allow my assistant to ease/ })
    await expect(writes).not.toBeChecked()
    await expect(writes).toBeDisabled()
    await expect(weekly).toBeEnabled()
    await weekly.check()
    await expect(weekly).toBeChecked()
    await expect(weekly).toBeEnabled()
    await expect(access).not.toBeChecked()
    await access.check()
    await expect(access).toBeChecked()
    await expect(access).toBeEnabled()
    await writes.check()
    await expect(writes).toBeChecked()
    await expect(writes).toBeEnabled()
    const permissions = page.getByRole('group', { name: 'Permissions', exact: true })
    for (const width of [320, 390, 1440]) {
      await page.setViewportSize({ width, height: 900 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${theme} permission overflow at ${width}px`).toBeLessThanOrEqual(1)
      await permissions.screenshot({ path: info.outputPath(`private-automation-permissions-${theme}-${width}.png`) })
    }
    await page.reload()
    await page.getByText('Private coach controls').click()
    await expect(weekly).toBeChecked()
    await expect(writes).toBeChecked()
    await access.uncheck()
    await expect(access).not.toBeChecked()
    await expect(access).toBeEnabled()
    await expect(weekly).toBeChecked()
    await expect(weekly).toBeEnabled()
    await expect(writes).not.toBeChecked()
    await expect(writes).toBeDisabled()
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
})
