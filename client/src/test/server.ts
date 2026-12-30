import { http, HttpResponse } from 'msw'
import { setupServer } from 'msw/node'
import type { Race, Reminders, RunData, StravaStatus, TrainingPlan } from '../lib/types'
import plan from './fixtures/plan-5k.json'
import races from './fixtures/races.json'
import { levelGuideUnknown, mediumPlan } from './level-fixtures'

// Fixtures are real responses captured from the API, so the UI is tested against the true contract.
export const racesFixture = races as Race[]
export const planFixture = plan as TrainingPlan

/** Strava sync as it is until the Strava app is configured: not offered. */
export const stravaOff: StravaStatus = {
  available: false,
  connected: false,
  status: null,
  includesPrivateRuns: false,
  connectedAt: null,
  lastSyncedAt: null,
  pending: 0,
  failed: 0,
  syncedRuns: 0,
}

/** Reminders as they are until the VAPID keys are configured: not offered. */
export const remindersOff: Reminders = { available: false, publicKey: null, devices: [] }

/** The secret in the runner's personal calendar link, and the one a reset gives. */
export const calendarToken = 'personal-calendar-token-0123456789abcdefghij'
export const newCalendarToken = 'new-calendar-token-0123456789abcdefghijklmn'

/** A runner's run data with nothing to check: no runs, no Strava. */
export const runDataEmpty: RunData = {
  sources: { uploads: 0, fit: 0, gpx: 0, tcx: 0, unknownFormat: 0, strava: 0, stravaConnected: false, stravaStatus: null, lastSyncedAt: null, stravaPending: 0 },
  totals: [],
  missing: { runs: 0, withoutHeartRate: 0, withoutElevation: 0, withoutSplits: 0, heartRateConsent: true },
  syncIssues: [],
}


export const lastPlanRequest: { body: unknown } = { body: undefined }

export const handlers = [
  // The waiting screen follows the wake through these; an awake server answers both at once.
  http.get('*/health/live', () => new HttpResponse('Healthy')),
  http.get('*/health/ready', () => new HttpResponse('Healthy')),
  http.get('*/api/v1/races', () => HttpResponse.json(racesFixture)),
  http.get('*/api/v1/me/run-data', () => HttpResponse.json(runDataEmpty)),
  http.get('*/api/v1/me/readiness', () => HttpResponse.json([])),
  // No running journey yet: no finished plans, recovery or maintenance.
  http.get('*/api/v1/me/journey', () => HttpResponse.json({ chapters: [], recovery: null, maintenance: null, hasMoreChapters: false, page: 0 })),
  http.get('*/api/v1/me/journey/races', () => HttpResponse.json({ races: [], majors: [] })),
  http.get('*/api/v1/me/shoes', () => HttpResponse.json([])),
  http.get('*/api/v1/me/shoes/unworn-runs', () => HttpResponse.json([])),
  http.post('*/api/v1/plans', async ({ request }) => {
    lastPlanRequest.body = await request.json()
    return HttpResponse.json(planFixture)
  }),
  // The wizard's read on the goal; nothing to judge it by, by default.
  http.post('*/api/v1/plans/goal', () => HttpResponse.json({ verdict: 'NotAssessed', summary: 'Add a recent result to check this goal.', reasons: [], suggestedGoal: null, fitnessToday: null, feasibility: 'InsufficientEvidence', factors: [], options: [], steps: [] })),
  // The runner's plan at each level; no suggestion, by default.
  http.post('*/api/v1/plans/levels', () => HttpResponse.json(levelGuideUnknown)),
  http.get('*/api/v1/me/plans/:id/level', () => HttpResponse.json(mediumPlan)),
  http.get('*/api/v1/me/journey/next-goals', () => HttpResponse.json({})),
  // Signed-in views list uploaded runs; none by default. Tests that need runs override this.
  http.get('*/api/v1/me/activities', () => HttpResponse.json([])),
  http.get('*/api/v1/me/activities/bests', () => HttpResponse.json([])),
  // A run's analysis is extra: without one the page shows the recording alone.
  http.get('*/api/v1/me/activities/:id/analysis', () => new HttpResponse(null, { status: 404 })),
  // The runs behind Home's long-term totals (ticks and uploads); none by default.
  http.get('*/api/v1/me/running', () => HttpResponse.json([])),
  http.get('*/api/v1/me/sync/strava', () => HttpResponse.json(stravaOff)),
  // A saved plan's check-ins; none by default.
  http.get('*/api/v1/me/plans/:id/check-ins', () => HttpResponse.json([])),
  // Sessions a held Strava run completes; none by default.
  http.get('*/api/v1/me/plans/:id/outlook', () => new HttpResponse(null, { status: 404 })),
  http.get('*/api/v1/me/plans/:id/strava-completions', () => HttpResponse.json([])),
  http.get('*/api/v1/me/reminders', () => HttpResponse.json(remindersOff)),
  // The runner's personal calendar link, and a new one when it's reset.
  http.get('*/api/v1/me/calendar', () => HttpResponse.json({ token: calendarToken })),
  http.post('*/api/v1/me/calendar/reset', () => HttpResponse.json({ token: newCalendarToken })),
  // No picture by default: the app shows initials.
  http.get('*/api/v1/me/photo', () => new HttpResponse(null, { status: 204 })),
  http.get('*/api/v1/predictions', ({ request }) => {
    const url = new URL(request.url)
    return HttpResponse.json({ distanceKm: Number(url.searchParams.get('toKm')), predictedTime: '01:51:20', paceSecondsPerKm: 316.6 })
  }),
]

export const server = setupServer(http.get('*/api/v1/me/beginner', () => new HttpResponse(null, { status: 204 })), ...handlers)
