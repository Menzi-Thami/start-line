import { expect, test } from '@playwright/test'

const fixture = 'http://127.0.0.1:5176/e2e/fixtures/move-run.html'

test('the visible row Move button is keyboard accessible and waits for confirmation @phone', async ({ page }) => {
  await page.goto(fixture)
  const move = page.locator('.workout-move').first()
  await expect(move).toBeVisible()
  await move.focus()
  await page.keyboard.press('Enter')
  const dialog = page.getByRole('dialog', { name: 'Move this run?' })
  await expect(dialog).toBeVisible()
  await expect(page.locator('#saved-state')).toHaveText('Not saved')
  await dialog.getByRole('group', { name: 'Available dates' }).getByRole('button').first().click()
  await dialog.getByRole('button', { name: 'Move run', exact: true }).click()
  await expect(page.locator('#saved-state')).toHaveText('Saved')
})

test('dragging a workout opens a compact confirmation that does not auto-save @phone', async ({ page }) => {
  await page.goto(fixture)
  const source = page.locator('.week-day-button[draggable="true"]').first()
  const from = await source.getAttribute('data-date')
  // Desktop drops on Monday strength. The mobile picker offers an empty Wednesday.
  const target = page.locator('.week-day-button[data-date]:not([draggable="true"])').first()
  const to = await target.getAttribute('data-date')
  if (!from || !to || from === to) throw new Error('Fixture must expose distinct source and destination')

  // Browser drag on desktop, fallback Move run button on mobile where long-press uses TouchEvents.
  if (test.info().project.name === 'phone') await page.getByRole('button', { name: 'Move run', exact: true }).click()
  else await source.dragTo(target)
  const dialog = page.getByRole('dialog', { name: 'Move this run?' })
  await expect(dialog).toBeVisible()
  await expect(page.locator('#saved-state')).toHaveText('Not saved')
  if (test.info().project.name === 'phone') {
    await dialog.getByRole('group', { name: 'Available dates' }).getByRole('button').first().click()
  }
  const phone = test.info().project.name === 'phone'
  if (!phone) await expect(dialog.getByRole('note')).toContainText('also have strength training')
  const confirm = dialog.getByRole('button', { name: phone ? 'Move run' : 'Move anyway', exact: true })
  await expect(confirm).toBeVisible()
  await expect(page.locator('#saved-state')).toHaveText('Not saved')
  await confirm.click()
  await expect(page.locator('#saved-state')).toHaveText('Saved')
  await expect(page.getByRole('dialog', { name: 'Run moved' }).getByText('Saved! Your training calendar has been updated.')).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
})

test('dropping a workout on another run offers a swap, saved only on confirm @phone', async ({ page }) => {
  await page.goto(fixture)
  const runs = page.locator('.week-day-button[draggable="true"]')
  if (test.info().project.name === 'phone') await page.getByRole('button', { name: 'Drop on another run' }).click()
  else await runs.first().dragTo(runs.nth(1))
  const dialog = page.getByRole('dialog', { name: 'Swap these runs?' })
  await expect(dialog).toBeVisible()
  await expect(dialog.getByText('Both workouts stay the same. They trade days.')).toBeVisible()
  await expect(page.locator('#saved-state')).toHaveText('Not saved')
  await dialog.getByRole('button', { name: 'Swap runs' }).click()
  await expect(page.locator('#saved-state')).toHaveText('Saved')
  await expect(page.getByRole('dialog', { name: 'Runs swapped' })).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(1)
})
