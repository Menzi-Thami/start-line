import { expect, test, type Page } from '@playwright/test'
import { readFileSync } from 'node:fs'
import { createHash } from 'node:crypto'
import type { NotificationPreferences } from '../src/lib/types'

const plan = JSON.parse(readFileSync(new URL('../src/test/fixtures/plan-5k.json', import.meta.url), 'utf8'))
const endpoint = 'https://fcm.googleapis.com/fcm/send/synthetic-notification-test'
const preferences: NotificationPreferences = {
  runCongratulations: true, trainingReviews: false, longRunPreparation: false, racePreparation: false,
  connectionAlerts: false, preparationAt: '18:00:00', quietStart: null, quietEnd: null,
}

async function setup(page: Page) {
  const publicKey = Buffer.from(new Uint8Array(65).fill(7)).toString('base64url')
  await page.addInitScript(({ endpoint }) => {
    // Synthetic installed-PWA capability, including in emulated iOS. This is not physical delivery evidence.
    Object.defineProperty(navigator, 'standalone', { configurable: true, value: true })
    let current: string | null = endpoint
    const make = () => ({ endpoint: current!, expirationTime: null,
      options: { applicationServerKey: new Uint8Array(65).fill(7).buffer },
      getKey: (name: string) => new Uint8Array(name === 'auth' ? 16 : 65).buffer,
      unsubscribe: async () => { current = null; return true },
    })
    Object.defineProperty(window, 'PushManager', { configurable: true, value: class {} })
    Object.defineProperty(window, 'Notification', { configurable: true, value: { permission: 'granted', requestPermission: async () => 'granted' } })
    Object.defineProperty(window, 'notificationTestBrowser', { value: {
      drop: () => { current = null },
      rotate: () => { current = 'https://web.push.apple.com/synthetic-rotated-device' },
    } })
    Object.defineProperty(navigator, 'serviceWorker', {
      configurable: true,
      value: { getRegistration: async () => ({ active: {}, pushManager: {
        getSubscription: async () => current ? make() : null,
        subscribe: async () => { current = 'https://web.push.apple.com/synthetic-repaired-device'; return make() },
      } }) },
    })
  }, { endpoint })
  let savedEndpoint = endpoint
  let registered = true
  let saved = { ...preferences }
  let morning = true
  let fail = false
  let testStatus = 'Accepted'
  const writes: Record<string, unknown>[] = []
  const inputs = { raceName: 'Parkrun PB', distanceKm: 5, raceDate: '2026-12-13', goalTime: '00:24:30', runDays: ['Tuesday', 'Thursday', 'Saturday', 'Sunday'], longRunDay: 'Sunday', planFrom: '2026-10-08', version: 1, experience: 'Regular' }
  const summary = { id: 'notification-plan', name: 'Parkrun PB', raceName: 'Parkrun PB', raceDate: '2026-12-13', createdAt: '2026-10-08T09:00:00Z', status: 'Active' }
  const device = () => ({ id: 'notification-device', deviceKey: createHash('sha256').update(savedEndpoint).digest('hex'), remindAt: '06:00:00', weekAhead: true, daily: true, morningReminders: morning, createdAt: '2026-10-08T09:00:00Z', preferences: saved })
  await page.route('**/api/v1/**', async route => {
    const request = route.request()
    const path = new URL(request.url()).pathname
    let data: unknown = []
    if (path === '/api/v1/me') data = { id: 'notification-runner', displayName: 'Alex', email: 'alex@example.test', timeZone: 'Africa/Johannesburg', units: 'Kilometres', privacyNoticeVersion: '2026-10-21', needsPrivacyConsent: false }
    else if (path === '/api/v1/plans') data = plan
    else if (path === '/api/v1/me/plans') data = [summary]
    else if (path.endsWith('/coach') || path === '/api/v1/me/plans/notification-plan') data = { ...summary, inputs, plan, coaching: [] }
    else if (path.endsWith('/photo')) data = { dataUrl: null }
    else if (path.endsWith('/strava')) data = { available: true, connected: false }
    else if (path.endsWith('/reminders')) data = { available: true, publicKey, devices: registered ? [device()] : [] }
    else if (path.endsWith('/reminders/devices') && request.method() === 'PUT') {
      if (fail) return route.fulfill({ status: 503, json: { title: 'Temporarily unavailable' } })
      const body = request.postDataJSON()
      writes.push(body)
      savedEndpoint = body.endpoint
      registered = true
      if (!body.repairDeviceId) { saved = body.preferences; morning = body.morningReminders }
      data = device()
    }
    else if (path.endsWith('/test')) {
      if (testStatus === 'SubscriptionExpired') registered = false
      data = { status: testStatus }
    }
    await route.fulfill({ json: data })
  })
  await page.clock.install({ time: new Date('2026-10-18T08:00:00Z') })
  return { saved: () => saved, writes, fail: (value: boolean) => { fail = value }, status: (value: string) => { testStatus = value } }
}

test('notification choices survive reload and recover from a failed save @phone', async ({ page }, info) => {
  const state = await setup(page)
  await page.goto('http://127.0.0.1:5176/e2e/fixtures/plan-edit.html?view=account')
  await page.getByText('Notifications', { exact: true }).click()
  // Core choices and connection controls stay visible; preparation and quiet hours wait under More options.
  await expect(page.getByLabel('Morning reminder time')).toBeVisible()
  await expect(page.getByRole('checkbox', { name: 'Quiet hours' })).toBeHidden()
  await page.getByText('More options', { exact: true }).click()
  const review = page.getByRole('checkbox', { name: 'Training adjustments ready to review' })
  await expect(page.getByRole('switch', { name: 'Reminders on this device' })).toBeChecked()
  await expect(review).not.toBeChecked()
  state.fail(true)
  await review.click()
  await expect(page.getByRole('alert')).toBeVisible()
  await expect(review).not.toBeChecked()
  state.fail(false)
  await review.check()
  await expect(review).toBeEnabled()
  await page.getByRole('checkbox', { name: 'Preparation the evening before a long run' }).check()
  await expect(review).toBeEnabled()
  await page.getByRole('checkbox', { name: 'A checklist the evening before race day' }).check()
  await expect(review).toBeEnabled()
  await page.getByRole('checkbox', { name: 'Quiet hours' }).check()
  await expect(review).toBeEnabled()
  expect(state.saved().quietStart).toBe('22:00:00')
  await page.reload()
  await page.getByText('Notifications', { exact: true }).click()
  await page.getByText('More options', { exact: true }).click()
  await expect(review).toBeChecked()
  await expect(page.getByRole('checkbox', { name: 'Quiet hours' })).toBeChecked()
  await expect(page.getByRole('checkbox', { name: /missed run/i })).toHaveCount(0)
  for (const width of [320, 390, 820]) {
    await page.setViewportSize({ width, height: 900 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
    await page.locator('fieldset.notification-choices').screenshot({ path: info.outputPath(`notification-settings-${width}.png`) })
  }
})

test('push destinations open preparation, weekly review and connection details @phone', async ({ page }, info) => {
  await setup(page)
  const base = 'http://127.0.0.1:5176/e2e/fixtures/plan-edit.html'
  // Race prep shows in race week: the reminder goes the day before the race.
  await page.clock.install({ time: new Date('2026-12-12T08:00:00Z') })
  await page.goto(`${base}?view=plan&prepare=race`)
  await expect(page.getByRole('heading', { name: 'Prepare for Parkrun PB' })).toBeVisible()
  await expect(page.locator('#race-prep').getByRole('table')).toContainText('24:30')
  await page.locator('.preparation-card').screenshot({ path: info.outputPath('race-preparation.png') })
  // Tomorrow's long run opens on that run's own day.
  await page.goto(`${base}?view=plan&prepare=long&date=2026-12-06`)
  await expect(page.getByRole('region', { name: 'Sunday 6 December 2026', exact: true })).toBeVisible()
  // The weekly review's reminder lands in Plan › Progress, already open.
  await page.goto(`${base}?view=home&review=1`)
  await expect(page.locator('.plan-weekly-review')).toHaveAttribute('open', '')
  await expect(page.getByRole('tab', { name: 'Progress', exact: true })).toHaveAttribute('aria-selected', 'true')
  await expect(page.getByRole('heading', { name: 'Should next week change?', exact: true })).toBeVisible()
  await page.goto(`${base}?view=account&settings=connections`)
  const connections = page.locator('details').filter({ has: page.locator('summary', { hasText: /^Connections$/ }) })
  await expect(connections).toHaveAttribute('open', '')
})


for (const theme of ['light', 'dark']) {
  test(`repair and test a missing or rotated notification connection (${theme}) @phone`, async ({ page }, info) => {
    const state = await setup(page)
    await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
    await page.goto('http://127.0.0.1:5176/e2e/fixtures/plan-edit.html?view=account&settings=notifications')
    await page.getByRole('checkbox', { name: 'Run congratulations' }).uncheck()
    await expect(page.getByRole('checkbox', { name: 'Run congratulations' })).toBeEnabled()
    for (const change of ['drop', 'rotate'] as const) {
      await page.evaluate(change => {
        const browser = (window as unknown as { notificationTestBrowser: { drop: () => void; rotate: () => void } }).notificationTestBrowser
        browser[change]()
        window.dispatchEvent(new Event('focus'))
      }, change)
      await expect(page.getByText(/notification connection needs attention/)).toBeVisible()
      await expect(page.getByRole('button', { name: 'Send test notification' })).toBeDisabled()
      state.fail(true)
      await page.getByRole('button', { name: 'Repair notification connection' }).click()
      await expect(page.getByRole('alert')).toBeVisible()
      state.fail(false)
      await page.getByRole('button', { name: 'Repair notification connection' }).click()
      await expect(page.getByRole('status')).toContainText('Notification connection repaired')
      expect(state.writes.at(-1)?.repairDeviceId).toBe('notification-device')
      await expect(page.getByRole('checkbox', { name: 'Run congratulations' })).not.toBeChecked()
      await page.getByRole('button', { name: 'Send test notification' }).click()
      await expect(page.getByRole('status')).toContainText('Acceptance does not confirm it appeared')
    }
    const section = page.locator('.reminder-settings')
    for (const width of [320, 390, 820, 1440]) {
      await page.setViewportSize({ width, height: 1000 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
      await section.screenshot({ path: info.outputPath(`notification-repair-${theme}-${width}.png`) })
    }
    state.status('SubscriptionExpired')
    await page.getByRole('button', { name: 'Send test notification' }).click()
    await expect(page.getByRole('alert')).toContainText('connection needs repair')
    await expect(page.getByRole('switch', { name: 'Reminders on this device' })).not.toBeChecked()
    await page.getByRole('button', { name: 'Repair notification connection' }).click()
    await expect(page.getByRole('status')).toContainText('Notification connection repaired')
    expect(state.writes.at(-1)).not.toHaveProperty('repairDeviceId')
    expect(state.saved().runCongratulations).toBe(false)
  })
}
