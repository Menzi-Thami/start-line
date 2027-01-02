import { test, expect } from '@playwright/test'

for (const [width, theme] of [[390, 'light'], [390, 'dark'], [1440, 'light']] as const) test(`@phone a waiting plan greets its runner, explains itself and starts on their days (${width} ${theme})`, async ({ page }) => {
  const subject = `synthetic-private-waiting-${width}-${theme}`
  await page.addInitScript(value => Object.defineProperty(window, 'syntheticPrivateSubject', { value }), subject)
  await page.addInitScript(value => localStorage.setItem('taperday:theme', value), theme)
  // The opening film covers Home and takes the first tap to skip it.
  await page.addInitScript(() => sessionStorage.setItem('taperday:member-intro-seen', '1'))
  await page.setExtraHTTPHeaders({ 'X-Test-User': subject })
  await page.setViewportSize({ width, height: 844 })
  await page.clock.setFixedTime(new Date('2026-10-08T09:00:00Z'))
  await page.goto('/e2e/fixtures/private-prescription.html?view=home')
  await expect(page.getByText('Hey Sam, your new plan is waiting for you 😉')).toBeVisible()
  await page.getByRole('button', { name: 'Show me' }).click()

  const dialog = page.getByRole('dialog')
  const fits = () => dialog.evaluate(element => element.scrollWidth <= element.clientWidth)
  for (const title of ['This is your plan', 'Your weeks', 'Why it looks like this', 'Easy runs', 'Long runs', 'Strong runs', 'Goal pace', 'Time trial', 'Hills', 'Rest', 'Race day']) {
    await expect(dialog.getByRole('heading', { name: title, exact: true })).toBeVisible()
    expect(await fits(), title).toBe(true)
    await dialog.getByRole('button', { name: 'Next' }).click()
  }

  for (const day of ['Tuesday', 'Thursday', 'Sunday']) await dialog.getByRole('checkbox', { name: day }).uncheck({ force: true })
  for (const day of ['Monday', 'Wednesday', 'Saturday']) await dialog.getByRole('checkbox', { name: day }).check({ force: true })
  await dialog.getByRole('radio', { name: 'Saturday' }).check({ force: true })
  await dialog.getByRole('button', { name: 'Use these days' }).click()
  await expect(dialog.getByRole('heading', { name: 'Your first week' })).toBeVisible()
  expect(await fits()).toBe(true)
  await dialog.getByRole('checkbox', { name: /want to use it/ }).check()
  await dialog.getByRole('button', { name: 'Start my plan' }).click()
  await expect(dialog.getByRole('heading', { name: 'You’re all set!' })).toBeVisible()
  await dialog.getByRole('button', { name: 'Let’s go' }).click()
  await expect(page.getByText('Hey Sam, your new plan is waiting for you 😉')).toHaveCount(0)
  await page.reload()
  await expect(page.getByRole('heading', { name: /Welcome back/ })).toBeVisible()
  await expect(page.getByText('Hey Sam, your new plan is waiting for you 😉')).toHaveCount(0)
})
