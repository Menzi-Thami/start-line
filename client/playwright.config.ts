import { defineConfig, devices } from '@playwright/test'

// End-to-end tests: the real API and a production build of the client, driven
// through a real browser. CI installs Playwright's Chromium; locally, set
// PW_CHANNEL=msedge to use the Edge already on the machine instead.
const api = 'http://localhost:5122'
const web = 'http://localhost:5173'

export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  // Includes the responsive, cross-theme WCAG journeys as well as the production app tests.
  // Individual test timeouts still fail hangs; this ceiling accommodates the expanded suite.
  globalTimeout: 20 * 60_000,
  maxFailures: process.env.CI ? 3 : 0,
  expect: { timeout: 15_000 },
  fullyParallel: false,
  // CI's machines have four cores. Each test file still runs in order; two files run side by side.
  workers: process.env.CI ? 2 : 1,
  retries: process.env.CI ? 1 : 0,
  forbidOnly: !!process.env.CI,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: web,
    channel: process.env.PW_CHANNEL,
    launchOptions: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH
      ? { executablePath: process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH, args: ['--no-sandbox'] }
      : {},
    // CI runs on UTC; PW_TZ lets a local run reproduce another time zone.
    timezoneId: process.env.PW_TZ,
    // The starting-gun intro is tested on its own; everywhere else it would only sit in front of the page.
    reducedMotion: 'reduce',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [
    { name: 'desktop', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } },
    { name: 'phone', use: { ...devices['Pixel 7'] }, grep: /@phone/ },
  ],
  webServer: [
    {
      // Account run-history journeys use actual React screens and hooks with synthetic API responses.
      // This test-only entry is served by Vite, never shipped in client/dist.
      command: 'npx vite --host 127.0.0.1 --port 5176 --strictPort',
      // Let Vite release its process lock before another suite starts.
      gracefulShutdown: { signal: 'SIGTERM', timeout: 5_000 },
      url: 'http://127.0.0.1:5176/e2e/fixtures/run-history.html',
      env: { VITE_API_BASE_URL: 'http://127.0.0.1:5176' },
      reuseExistingServer: !process.env.CI,
    },
    {
      // A non-Development environment skips the startup migration, so no database is needed:
      // building and sharing plans is stateless, and accounts stay off without sign-in settings.
      command: `dotnet run --project ../src/StartLine.API -c Release -p:UseAppHost=false --no-launch-profile --urls ${api}`,
      url: `${api}/health/live`,
      env: {
        ASPNETCORE_ENVIRONMENT: 'E2E',
        Cors__AllowedOrigins__0: web,
        ConnectionStrings__StartLine: 'Server=127.0.0.1,1;Database=Unused;User Id=e2e;Password=unused;TrustServerCertificate=True',
      },
      reuseExistingServer: !process.env.CI,
      timeout: 240_000,
    },
    {
      command: 'npm run build -- --mode e2e && npx vite preview --port 5173 --strictPort',
      gracefulShutdown: { signal: 'SIGTERM', timeout: 5_000 },
      url: web,
      env: { VITE_API_BASE_URL: api },
      reuseExistingServer: !process.env.CI,
      timeout: 240_000,
    },
  ],
})
