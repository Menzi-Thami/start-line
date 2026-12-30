import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'
import { shortHalf, shortHalfAnalysis } from '../src/test/race-analysis'

test.use({ baseURL: 'http://127.0.0.1:5176' })

for (const theme of ['light', 'dark'] as const) {
  test(`a race is reviewed calmly, with the full analysis one tap away (${theme}) @phone`, async ({ page }, info) => {
    await page.addInitScript(theme => localStorage.setItem('taperday:theme', theme), theme)
    let answered = false
    await page.route('**/api/v1/**', route => {
      const path = new URL(route.request().url()).pathname
      if (path.endsWith('/race-result')) { answered = true; return route.fulfill({ json: {} }) }
      if (path.endsWith('/analysis')) return route.fulfill({ json: { ...shortHalfAnalysis, activityId: 'synthetic-assessed-run', race: { ...shortHalfAnalysis.race, result: answered
        ? { id: 'r', planId: 'synthetic-plan', outcome: 'Finished', raceDate: '2026-10-11', finishTime: null, distanceKm: null, activityId: null, note: null, goalTime: null, versusGoal: null, version: 'v1', createdAt: '', updatedAt: '', timeKind: 'Unspecified' } : null } } })
      if (path === '/api/v1/me/activities/synthetic-assessed-run') return route.fulfill({ json: { ...shortHalf, id: 'synthetic-assessed-run' } })
      return route.fulfill({ json: [] })
    })
    await page.goto('/e2e/fixtures/session-purpose-scoring.html')
    const card = page.getByRole('region', { name: 'Race review' })
    await expect(card.getByText('Did you finish the race?')).toBeVisible()
    await expect(card).toContainText('0.8 km short')
    await page.getByRole('button', { name: 'Full analysis' }).click()
    const full = page.getByRole('region', { name: 'Full analysis' })
    await expect(full.getByText('What might explain it')).toBeVisible()
    await full.getByText('Pacing breakdown', { exact: true }).click()
    await expect(full.getByRole('row')).toHaveCount(6)
    for (const width of [320, 390, 1440]) {
      await page.setViewportSize({ width, height: 900 })
      expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `${theme} overflow at ${width}px`).toBeLessThanOrEqual(1)
      await card.screenshot({ path: info.outputPath(`race-${theme}-${width}.png`) })
      await full.screenshot({ path: info.outputPath(`full-${theme}-${width}.png`) })
    }
    expect((await new AxeBuilder({ page }).include('.race-review').include('.run-analysis').analyze()).violations).toEqual([])
    await card.getByRole('button', { name: 'I finished', exact: true }).click()
    await expect(card.getByText(/You finished\. Your watch recorded 20\.3 km of it/)).toBeVisible()
  })
}
