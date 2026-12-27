import { expect, test, type Locator, type Page } from '@playwright/test'
import AxeBuilder from '@axe-core/playwright'

async function fits(page: Page) {
  for (const width of [320, 390, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
  }
  await page.setViewportSize({ width: 390, height: 900 })
}

async function clean(page: Page, card: Locator, path: string) {
  await fits(page)
  await card.screenshot({ path })
  expect((await new AxeBuilder({ page }).include('#root').analyze()).violations).toEqual([])
}

for (const theme of ['light', 'dark'])
  test(`from a finished race to the next plan, with its goal weighed up, in ${theme} @phone`, async ({ page }, info) => {
    await page.addInitScript(value => localStorage.setItem('taperday:theme', value), theme)
    await page.goto('http://127.0.0.1:5176/e2e/fixtures/goal-feasibility.html')
    const next = page.getByRole('region', { name: 'You finished in 4:07:30.' })
    await expect(next.getByRole('radio', { name: /4:00:00 Recommended/ })).toBeChecked()
    await next.getByText('Explore other distances').click()
    await expect(next.getByRole('radio', { name: /Half marathon/ })).toBeVisible()
    // One goal to a row, each big enough to tap.
    const rows = await next.locator('.next-goal').evaluateAll(all => all.map(row => row.getBoundingClientRect()).map(({ top, height }) => ({ top, height })))
    expect(new Set(rows.map(row => row.top)).size).toBe(rows.length)
    for (const row of rows) expect(row.height).toBeGreaterThanOrEqual(44)
    await clean(page, next, info.outputPath(`next-goals-${theme}.png`))

    await next.getByRole('radio', { name: /3:50:00/ }).check()
    await next.getByRole('button', { name: 'Build my next plan' }).click()
    await expect(page.getByText(/filled in from your last plan/)).toBeVisible()
    for (let step = 0; step < 3; step++) await page.getByRole('button', { name: 'Continue' }).click()
    const card = page.getByRole('region', { name: 'Your goal is aggressive' })
    await expect(card).toContainText('Needs work')
    await card.getByText('Compare other goals').click()
    await clean(page, card, info.outputPath(`goal-preview-${theme}.png`))

    await card.getByRole('button', { name: 'Choose 4:05:00, realistic' }).click()
    await expect(page.getByText(/^4:05:00\./)).toBeVisible()
    await expect(page.getByRole('button', { name: 'Build my plan' })).toBeEnabled()
  })
