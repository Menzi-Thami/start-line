import { expect, test, type Page, type TestInfo } from '@playwright/test'
import { fileURLToPath } from 'node:url'
import Axe from './axe'

// Synthetic fixture only (no account data): the compact workout card on the dedicated day page.
test.use({ baseURL: 'http://127.0.0.1:5176' })

const shot = (info: TestInfo, name: string) =>
  info.project.use.browserName && info.project.use.browserName !== 'chromium'
    ? info.outputPath(name)
    : fileURLToPath(new URL(`../../docs/qa/2026-12-02/workout-card/${name}`, import.meta.url))

const overflow = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth - innerWidth)

for (const theme of ['light', 'dark'] as const) {
  for (const width of [320, 375, 390, 430, 1280]) {
    test(`workout card, ${theme}, ${width}px: upcoming and completed`, async ({ page }, info) => {
      await page.emulateMedia({ colorScheme: theme })
      await page.setViewportSize({ width, height: 900 })
      const errors: string[] = []
      page.on('pageerror', error => errors.push(error.message))

      await page.goto('/e2e/fixtures/workout-card.html?view=upcoming')
      const planned = page.getByRole('region', { name: 'Planned' })
      const stages = planned.getByRole('list', { name: '3 × 6 min Tempo stages' })
      await expect(stages).toBeVisible()
      await expect(planned.getByText('~10 km')).toBeVisible()
      await expect(planned.getByText('Tempo pace /km')).toBeVisible()
      await expect(stages.getByText('Tempo intervals')).toBeVisible()
      await expect(planned.getByText('Cool-down').locator('xpath=ancestor::li[1]')).toContainText('3.6 km')
      await expect(planned.getByText('How to run it')).toHaveCount(0)
      await expect(planned.getByText(/never all-out/)).toBeHidden()
      await expect(planned.getByRole('button', { name: 'Download workout (.FIT)' })).toBeVisible()
      expect(await overflow(page)).toBeLessThanOrEqual(1)
      await page.screenshot({ path: shot(info, `upcoming-${theme}-${width}.png`), fullPage: true })

      // Keyboard: the notes open from the keyboard and show the plan's own words once.
      const notes = planned.locator('summary', { hasText: 'Workout notes' })
      await notes.focus()
      await page.keyboard.press('Enter')
      await expect(planned.getByText(/never all-out/)).toBeVisible()
      await expect(planned.getByText(/never all-out/)).toHaveCount(1)

      await page.goto('/e2e/fixtures/workout-card.html?view=completed')
      // The recorded run leads; the plan waits, collapsed, under "Review planned workout", with no download.
      await expect(page.getByRole('button', { name: 'View run analysis →' })).toBeVisible()
      const review = page.locator('details', { has: page.locator('summary', { hasText: 'Review planned workout' }) })
      await expect(review).not.toHaveAttribute('open')
      await expect(page.getByRole('button', { name: 'Download workout (.FIT)' })).toHaveCount(0)
      await page.screenshot({ path: shot(info, `completed-${theme}-${width}.png`), fullPage: true })
      await review.locator(':scope > summary').click()
      await expect(review.getByText('Hill reps')).toBeVisible()
      await expect(review.getByText('Jog back down', { exact: true })).toBeVisible()
      expect(await overflow(page)).toBeLessThanOrEqual(1)
      await page.screenshot({ path: shot(info, `completed-open-${theme}-${width}.png`), fullPage: true })

      if (width === 390) {
        const audit = await new Axe({ page }).withTags(['wcag2a', 'wcag2aa']).analyze()
        expect(audit.violations.map(v => `${v.id}: ${v.nodes.map(n => n.target.join(' ')).join(', ')}`)).toEqual([])
      }
      expect(errors).toEqual([])
    })
  }
}

test('workout card in miles reads pace per mile', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 900 })
  await page.goto('/e2e/fixtures/workout-card.html?view=upcoming&units=mi')
  const planned = page.getByRole('region', { name: 'Planned' })
  await expect(planned.getByText('~6 mi')).toBeVisible()
  await expect(planned.getByText('Tempo pace /mi')).toBeVisible()
  await expect(planned.getByText('8:03–8:27').first()).toBeVisible()
})
