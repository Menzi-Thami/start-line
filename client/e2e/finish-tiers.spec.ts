import { expect, test, type Page } from '@playwright/test'
import { fileURLToPath } from 'node:url'

// One finish film, four sizes (FinishLineFilm's TIERS). Screenshots land in docs/qa/2026-12-11/finish-tiers once the
// film has settled, so the pull request can show each size in light and dark.
const FIXTURE = 'http://127.0.0.1:5176/e2e/fixtures/finish-film.html'
const shot = (name: string) => fileURLToPath(new URL(`../../docs/qa/2026-12-11/finish-tiers/${name}.png`, import.meta.url))
const theme = (page: Page, value: 'light' | 'dark') => page.evaluate((t) => { document.documentElement.dataset.theme = t }, value)
// Settled = the last beat (the button) has finished and nothing else is still playing, bar the runner's looping hop.
const settled = (page: Page) => page.waitForFunction(() => {
  const last = document.querySelector('.finish-film-actions')?.getAnimations() ?? []
  return last.length > 0 && last.every(a => a.playState === 'finished')
    && document.getAnimations().every(a => a.playState !== 'running' || a.effect?.getTiming().iterations === Infinity)
}, null, { timeout: 10_000 })

const TIERS = [
  { km: 5, tier: '5k', weeks: 8 },
  { km: 10, tier: '10k', weeks: 10 },
  { km: 21.1, tier: 'half', weeks: 12 },
  { km: 42.2, tier: 'marathon', weeks: 16 },
] as const

test.describe('finish film tiers', () => {
  // The suite turns motion off everywhere else; the film is the point here.
  test.use({ reducedMotion: 'no-preference' })

  for (const { km, tier, weeks } of TIERS) {
    test(`the ${tier} film settles on a phone in light and dark @phone`, async ({ page }) => {
      await page.setViewportSize({ width: 375, height: 812 })
      await page.goto(`${FIXTURE}?km=${km}&weeks=${weeks}`)
      const film = page.getByRole('dialog', { name: 'YOU DID IT.' })
      await expect(film).toHaveAttribute('data-tier', tier)
      await settled(page)
      await expect(film.getByRole('button', { name: 'See my training story' })).toBeFocused()
      expect(await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)).toBeLessThanOrEqual(1)
      await page.screenshot({ path: shot(`${tier}-phone-light`) })
      await theme(page, 'dark')
      await settled(page)
      await page.screenshot({ path: shot(`${tier}-phone-dark`) })
    })
  }

  test('the marathon film on a desktop, and the race film for an ultra', async ({ page }) => {
    await page.goto(`${FIXTURE}?km=42.2&weeks=16`)
    await settled(page)
    await page.screenshot({ path: shot('marathon-desktop-light') })
    await theme(page, 'dark')
    await settled(page)
    await page.screenshot({ path: shot('marathon-desktop-dark') })

    await page.goto(`${FIXTURE}?km=56&weeks=20&variant=race`)
    const film = page.getByRole('dialog', { name: 'RACE FINISHED.' })
    await expect(film).toHaveAttribute('data-tier', 'marathon')
    await expect(film.locator('.finish-film-bib')).toHaveText('56K')
    await settled(page)
    await page.screenshot({ path: shot('ultra-race-desktop-light') })
  })

  test('with reduced motion every beat is simply there', async ({ page }) => {
    await page.emulateMedia({ reducedMotion: 'reduce' })
    await page.goto(`${FIXTURE}?km=42.2&weeks=16`)
    const film = page.getByRole('dialog', { name: 'YOU DID IT.' })
    await expect(film).toBeVisible()
    expect(await page.evaluate(() => document.getAnimations().length)).toBe(0)
    await expect(film.locator('.finish-film-weeks li')).toHaveCount(16)
  })
})
