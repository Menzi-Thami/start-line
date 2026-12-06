import { defineConfig } from '@playwright/test'

// Requires STARTLINE_TEST_SQL for a disposable local database. No mocked API routes.
export default defineConfig({
  testDir: './persisted-e2e', workers: 1, timeout: 60_000,
  use: { baseURL: 'http://127.0.0.1:5178', reducedMotion: 'reduce', timezoneId: 'UTC',
    extraHTTPHeaders: { 'X-Test-User': 'synthetic-private-browser-owner' },
    launchOptions: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH ? { executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH, args: ['--no-sandbox'] } : {},
    screenshot: 'only-on-failure', trace: 'retain-on-failure' },
  webServer: [
    // Kestrel becomes live before the synthetic accounts are seeded. Wait for the host's completed setup.
    { command: 'dotnet run --project ../tests/StartLine.PrivatePlan.BrowserHost -c Release', wait: { stdout: /Synthetic persisted browser host ready on loopback port 5142\./ }, timeout: 240_000 },
    { command: 'npx vite --host 127.0.0.1 --port 5178 --strictPort', gracefulShutdown: { signal: 'SIGTERM', timeout: 5_000 }, url: 'http://127.0.0.1:5178/e2e/fixtures/private-prescription.html', env: { VITE_API_BASE_URL: 'http://127.0.0.1:5142' } },
  ],
})
