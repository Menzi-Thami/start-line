import { expect, test } from '@playwright/test'
import AxeBuilder from '@axe-core/playwright'

test.use({ timezoneId: 'Africa/Johannesburg' })
for (const theme of ['light', 'dark']) {
  test(`weekly coach separates dates, whole-week distance and matched sessions in ${theme} @phone`, async ({ page }, info) => {
    await page.clock.install({ time: new Date('2027-05-11T07:00:00Z') })
    await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
    await page.goto('http://127.0.0.1:5176/e2e/fixtures/weekly-coach.html')
    const card = page.getByRole('region', { name: 'Your coach’s week' })
    await expect(card).toContainText('Reviewed: 12 Oct–18 Oct 2026')
    await expect(card).toContainText('23.4 km across the whole week')
    await expect(card).toContainText('Matched plan sessions: 0 of 1 (12 km scheduled)')
    await expect(card).toContainText('only part of the reviewed week')
    await expect(card).toContainText('Unmatched sessions need confirmation')
    await expect(card).not.toContainText(/Today:|Last week|Target missed/)
    for (const width of [320, 390, 820, 1440]) {
      await page.setViewportSize({ width, height: 1100 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
      await card.screenshot({ path: info.outputPath(`weekly-coach-${theme}-${width}.png`) })
    }
    await page.getByRole('button', { name: 'Missing distance', exact: true }).click()
    await expect(card).toContainText('total may be incomplete')
    await expect(card.getByRole('heading', { name: 'Worth noting' })).toHaveCount(0)
    await page.getByRole('button', { name: 'Effort guide', exact: true }).click()
    await expect(card).toContainText('estimated 155 bpm easy-effort guide')
    await expect(card).toContainText('Use them with how the run felt')
    await expect(card).not.toContainText('Easy should stay under')
    await card.screenshot({ path: info.outputPath(`weekly-coach-guide-${theme}.png`) })
    await page.getByRole('button', { name: 'Partial recorded run', exact: true }).click()
    await expect(card).toContainText('Matched plan sessions: 1 of 1')
    await expect(card).toContainText('5 km of 12 km scheduled')
    await expect(card).not.toContainText('Unmatched sessions need confirmation')
    await page.getByRole('button', { name: 'On pace, high effort', exact: true }).click()
    await expect(card).toContainText('Holding steady.')
    await expect(card).toContainText('work pace held for 24 of 24 min')
    await expect(card).toContainText('felt 9/10 against 6/10 planned')
    await expect(card.getByRole('button', { name: 'Accept change' })).toHaveCount(0)
    for (const width of [320, 390, 820, 1440]) {
      await page.setViewportSize({ width, height: 1100 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
      expect((await new AxeBuilder({ page }).include('.personal-coach').analyze()).violations).toEqual([])
      await card.screenshot({ path: info.outputPath(`weekly-coach-effort-${theme}-${width}.png`) })
    }
    await page.getByRole('button', { name: 'Older pace suggestion', exact: true }).click()
    await expect(card).toContainText('Review needed:')
    await expect(card).toContainText('no longer supports faster paces')
    await expect(card.getByRole('button', { name: 'Accept change' })).toHaveCount(0)
    await card.getByRole('button', { name: 'Keep my plan', exact: true }).click()
    await expect(card).toContainText('You kept your plan as written')

  })
}
