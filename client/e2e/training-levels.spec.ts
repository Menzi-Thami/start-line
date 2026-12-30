import { expect, test, type Page } from '@playwright/test'
import AxeBuilder from './axe'
import { openDisclosure } from './navigation'
import { addDays, formatDate } from '../src/lib/format'
import type { GeneratePlanRequest } from '../src/lib/types'

const switching = 'http://127.0.0.1:5176/e2e/fixtures/training-levels.html'
const today = new Date().toISOString().slice(0, 10)
const raceDate = addDays(today, 140)

/** An invented marathon, up to the last step, touching nothing that has an answer already. */
async function reviewMarathon(page: Page) {
  await page.route('**/api/v1/races/search**', (route) => route.fulfill({ json: [] }))
  await page.goto('/')
  await page.getByRole('radio', { name: /Add a race manually/ }).check()
  await page.getByRole('textbox', { name: 'Name (optional)', exact: true }).fill('Riverside Marathon')
  await page.getByRole('radio', { name: 'Marathon', exact: true }).check()
  await page.getByLabel('Race date', { exact: true }).click()
  const calendar = page.getByRole('dialog', { name: 'Choose a date', exact: true })
  const day = calendar.getByRole('button', { name: formatDate(raceDate, 'long'), exact: true })
  for (let months = 0; months < 6 && !await day.count(); months++) await calendar.getByRole('button', { name: 'Next month', exact: true }).click()
  await day.click()
  await page.getByRole('button', { name: 'Continue', exact: true }).click()
  await page.getByRole('group', { name: 'Suggested goal times' }).getByRole('button', { name: /Steady/ }).click()
  for (let step = 0; step < 2; step++) await page.getByRole('button', { name: 'Continue', exact: true }).click()
  await expect(page.getByRole('group', { name: 'How hard should your plan be?' })).toBeVisible()
}

/** Builds the plan with the real API, and gives back what was asked of it. */
async function build(page: Page) {
  const asked = page.waitForRequest((request) => request.method() === 'POST' && new URL(request.url()).pathname.endsWith('/api/v1/plans'))
  await page.getByRole('button', { name: 'Build my plan', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Riverside Marathon', exact: true })).toBeVisible()
  return (await asked).postDataJSON() as GeneratePlanRequest
}

async function clean(page: Page, scope: string) {
  for (const width of [320, 390, 768, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `fits ${width}px`).toBeLessThanOrEqual(1)
  }
  await page.setViewportSize({ width: 320, height: 900 })
  for (const card of await page.locator('.level-card').all()) expect((await card.boundingBox())!.height).toBeGreaterThanOrEqual(44)
  expect((await new AxeBuilder({ page }).include(scope).analyze()).violations).toEqual([])
}

test('a marathon built on the defaults alone is a Medium plan @phone', async ({ page }) => {
  await reviewMarathon(page)
  await expect(page.getByRole('radio', { name: 'Medium', exact: true }).first()).toBeChecked()
  expect(await build(page)).toMatchObject({ version: 5, level: 'Medium', workouts: null, currentWeeklyKm: null })
  await expect(page.locator('.plan-facts')).toContainText('Medium plan')
  expect(new URL(page.url()).searchParams.get('lvl')).toBe('medium')
})

test('a hard plan can have medium workouts, and the link keeps both @phone', async ({ page }) => {
  await reviewMarathon(page)
  await page.getByLabel(/normal week/).fill('55')
  await page.getByRole('group', { name: 'How hard should your plan be?' }).getByRole('radio', { name: 'Hard', exact: true }).check()
  // The real numbers for these answers, once they're in.
  await openDisclosure(page, 'Compare how long your runs get')
  await expect(page.getByRole('row', { name: /^Longest run/ })).toBeVisible()
  await openDisclosure(page, 'More options')
  await page.getByRole('group', { name: 'Workout difficulty' }).getByRole('radio', { name: 'Medium', exact: true }).check()
  expect(await build(page)).toMatchObject({ version: 5, level: 'Hard', workouts: 'Medium', currentWeeklyKm: 55 })
  await expect(page.locator('.plan-facts')).toContainText('Hard plan, medium workouts')
  await page.reload()
  await expect(page.locator('.plan-facts')).toContainText('Hard plan, medium workouts')
})

test('a runner sees the new weeks before their plan gets easier @phone', async ({ page }) => {
  await page.goto(switching)
  await page.locator('details.change-plan > summary').click()
  await page.getByRole('button', { name: 'Make it easier or harder' }).click()
  const levels = page.getByRole('group', { name: 'How hard should your plan be?' })
  await expect(levels.getByRole('radio', { name: 'Medium', exact: true })).toBeChecked()
  await expect(levels.getByText('Suggested for you')).toBeVisible()
  await levels.getByRole('radio', { name: 'Easy', exact: true }).check()
  await page.getByRole('button', { name: 'Show what changes' }).click()
  await expect(page.getByRole('heading', { name: 'Easy plan', exact: true })).toBeFocused()
  await expect(page.getByRole('row', { name: 'Longest run 31 26' })).toBeVisible()
  await expect(page.locator('.level-weeks > li').first()).toBeVisible()
  await expect(page.locator('.plan-facts')).toContainText('Medium plan')
  await page.getByRole('button', { name: 'Use this plan' }).click()
  await expect(page.locator('.plan-facts')).toContainText('Easy plan')
  await expect(page.getByRole('status')).toContainText('Your plan has changed: easy plan from')
})

for (const theme of ['light', 'dark'] as const)
  test(`choosing and changing a level read well on a small phone, in ${theme} @phone`, async ({ page }) => {
    await page.addInitScript((value) => localStorage.setItem('taperday:theme', value), theme)
    await page.emulateMedia({ colorScheme: theme })
    await reviewMarathon(page)
    await openDisclosure(page, 'Compare how long your runs get')
    await openDisclosure(page, 'More options')
    await clean(page, 'form')

    await page.goto(`${switching}?older`)
    await page.locator('details.change-plan > summary').click()
    await page.getByRole('button', { name: 'Make it easier or harder' }).click()
    await expect(page.getByText(/Your plan was made before you could choose/)).toBeVisible()
    await openDisclosure(page, 'Compare how long your runs get')
    await expect(page.getByRole('row', { name: 'Longest run 26 31 34' })).toBeVisible()
    await clean(page, '#root')
    await page.getByRole('group', { name: 'How hard should your plan be?' }).getByRole('radio', { name: 'Easy', exact: true }).check()
    await page.getByRole('button', { name: 'Show what changes' }).click()
    await expect(page.getByRole('heading', { name: 'Easy plan', exact: true })).toBeVisible()
    await clean(page, '#root')
  })
