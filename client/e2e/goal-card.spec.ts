import { expect, test } from '@playwright/test'
import AxeBuilder from '@axe-core/playwright'

for (const theme of ['light', 'dark'])
  for (const direction of ['faster', 'slower'])
    test(`a ${direction} goal is previewed before it is taken in ${theme} @phone`, async ({ page }, info) => {
      await page.addInitScript(value => localStorage.setItem('taperday:theme', value), theme)
      await page.goto(`http://127.0.0.1:5176/e2e/fixtures/goal-card.html${direction === 'slower' ? '?slower=1' : ''}`)
      const card = page.getByRole('region', { name: 'Race goal review' })
      await expect(card.getByRole('listitem')).toHaveCount(0)
      await card.getByRole('button', { name: direction === 'faster' ? 'Preview upgrade' : 'Preview change' }).click()
      await expect(card).toContainText('Race pace:')
      await expect(card).toContainText('Your completed runs, race date and running days stay as they are.')
      for (const width of [320, 390, 1440]) {
        await page.setViewportSize({ width, height: 900 })
        expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
        await card.screenshot({ path: info.outputPath(`goal-${direction}-${theme}-${width}.png`) })
      }
      expect((await new AxeBuilder({ page }).include('[aria-label="Race goal review"]').analyze()).violations).toEqual([])
      await card.getByRole('button', { name: /^Train for/ }).click()
      await expect(card.getByRole('alert')).toContainText('Review your goal again')
    })
