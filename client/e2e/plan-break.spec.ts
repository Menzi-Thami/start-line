import { expect, test, type Page } from '@playwright/test'
import AxeBuilder from './axe'

const url = 'http://127.0.0.1:5176/e2e/fixtures/plan-break.html'

async function clean(page: Page, path: string, own: number) {
  for (const width of [320, 390, 768, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth), `fits ${width}px`).toBeLessThanOrEqual(1)
  }
  await page.setViewportSize({ width: own, height: 900 })
  await page.screenshot({ path, fullPage: true, animations: 'disabled' })
  expect((await new AxeBuilder({ page }).include('#root').analyze()).violations).toEqual([])
}

for (const theme of ['light', 'dark'] as const)
  test(`a runner plans a break, comes home to it and is welcomed back, in ${theme} @phone`, async ({ page }, info) => {
    const own = info.project.name === 'phone' ? 390 : 1440
    await page.addInitScript((value) => localStorage.setItem('taperday:theme', value), theme)
    await page.emulateMedia({ colorScheme: theme })
    await page.goto(url)
    await page.getByText('Change my plan').click()
    await page.getByRole('button', { name: 'Plan a break' }).click()
    await page.getByLabel('First day away').fill('2026-10-26')
    await page.getByLabel('Back to training on').fill('2026-11-05')
    await page.getByRole('radio', { name: /Flexible training/ }).check()
    await page.getByRole('checkbox', { name: 'Wednesday' }).check()
    for (const row of await page.locator('.break-choices label, .break-days label').all()) expect((await row.boundingBox())!.height).toBeGreaterThanOrEqual(44)
    await clean(page, info.outputPath(`break-form-${theme}.png`), own)

    await page.getByRole('button', { name: 'Show what changes' }).click()
    await expect(page.getByRole('row', { name: 'Return week 24 km 15.5 km' })).toBeVisible()
    await clean(page, info.outputPath(`break-impact-${theme}.png`), own)
    await page.getByRole('button', { name: 'Confirm break' }).click()
    await expect(page.getByRole('status')).toHaveText('Your break is saved. Nothing from it counts as missed.')

    await page.goto(`${url}?today=2026-10-30`)
    const away = page.getByRole('region', { name: 'Your training break' })
    await expect(away).toContainText('6 days remaining')
    await away.getByRole('button', { name: 'Extend break' }).click()
    await clean(page, info.outputPath(`break-home-${theme}.png`), own)

    await page.goto(`${url}?today=2026-11-05`)
    const back = page.getByRole('region', { name: 'Back from your break' })
    await expect(back).toContainText('We’ve adjusted your first week back.')
    await clean(page, info.outputPath(`break-back-${theme}.png`), own)
    await back.getByRole('button', { name: 'Ready to train' }).click()
    await expect(back).toBeHidden()
  })

test('a break nobody saw coming can be entered afterwards @phone', async ({ page }, info) => {
  await page.goto(url)
  await page.getByText('Change my plan').click()
  await page.getByRole('button', { name: 'Plan a break' }).click()
  await page.getByLabel('Reason').selectOption('Illness')
  await page.getByLabel('First day away').fill('2026-10-17')
  await page.getByLabel('Back to training on').fill('2026-10-22')
  await page.getByRole('button', { name: 'Show what changes' }).click()
  await expect(page.getByRole('heading', { name: 'Good to have you back' })).toBeVisible()
  await expect(page.getByText(/Runs you logged since .* stay/)).toBeVisible()
  await clean(page, info.outputPath('break-late.png'), info.project.name === 'phone' ? 390 : 1440)
})
