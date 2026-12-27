import { expect, test, type Page } from '@playwright/test'
import AxeBuilder from '@axe-core/playwright'

const says: Record<string, string[]> = {
  distance: ['This week adds a little distance.', 'Run a timed 5 or 10 km', 'Long-run endurance: building'],
  longrun: ['finishes a little quicker than it starts', 'your strong weeks still count', 'Long-run endurance: strong'],
  restart: ['Your distance restarts from what you’ve been running', 'Long-run endurance: fading'],
}

async function fits(page: Page) {
  for (const width of [320, 390, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
  }
}

for (const theme of ['light', 'dark'])
  test(`a weekly review explains each kind of change in ${theme} @phone`, async ({ page }, info) => {
    await page.addInitScript(value => localStorage.setItem('taperday:theme', value), theme)
    for (const [show, words] of Object.entries(says)) {
      await page.goto(`http://127.0.0.1:5176/e2e/fixtures/weekly-review.html?show=${show}`)
      const card = page.getByRole('region', { name: 'Review upcoming training' })
      for (const text of words) await expect(card).toContainText(text)
      await fits(page)
      await page.setViewportSize({ width: 390, height: 900 })
      await card.screenshot({ path: info.outputPath(`review-${show}-${theme}.png`) })
      expect((await new AxeBuilder({ page }).include('[aria-label="Review upcoming training"]').analyze()).violations).toEqual([])
    }
  })

for (const theme of ['light', 'dark'])
  test(`the privacy notice says when AI is used in ${theme}`, async ({ page }, info) => {
    await page.addInitScript(value => localStorage.setItem('taperday:theme', value), theme)
    await page.goto('http://127.0.0.1:5176/e2e/fixtures/weekly-review.html?show=privacy')
    const heading = page.getByRole('heading', { name: 'When AI is used' })
    await heading.scrollIntoViewIfNeeded()
    await expect(page.getByText('Never your name, email, notes, runs')).toBeVisible()
    await fits(page)
    await page.setViewportSize({ width: 390, height: 900 })
    await heading.locator('..').screenshot({ path: info.outputPath(`privacy-ai-${theme}.png`) })
  })
