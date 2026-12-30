import { render, screen, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { expect, it } from 'vitest'
import { AuthContext, accountsOff } from '../../app/auth-context'
import type { PerformanceOutlook } from '../../lib/types'
import { server } from '../../test/server'
import { PerformanceOutlookCard } from './PerformanceOutlookCard'

const signedIn = { ...accountsOff, enabled: true, getToken: async () => 'token' }
const show = () => render(<AuthContext.Provider value={signedIn}><PerformanceOutlookCard planId="plan" refreshKey="" units="km" /></AuthContext.Provider>)

const data: PerformanceOutlook = {
  raceAim: '03:45:00', runs: 5, stravaRuns: 4, longestRunKm: 18, typicalWeeklyKm: 42, expiresAt: null,
  outlook: {
    status: 'Estimate', goalVerdict: 'AtRisk', goalSeconds: 14340, lowerSeconds: 14000, upperSeconds: 17000, centralSeconds: 15500,
    confidence: 'Low', evidenceCount: 1, latestResultDate: '2030-04-18', summary: '', reasons: [],
  },
}

it('shows the estimate, the race goal and the training target as three separate facts', async () => {
  server.use(http.get('*/api/v1/me/plans/plan/outlook', () => HttpResponse.json(data)))
  show()
  expect(await screen.findByText('About 4:18:20')).toBeVisible()
  expect(screen.getByText('Sub 3:45:00')).toBeVisible()
  expect(screen.getByText('3:59:00')).toBeVisible()
  expect(screen.getByText(/From 5 recent runs · Longest 18 km · Typical week 42 km/)).toBeVisible()
})

it('shows nothing when the outlook cannot be read', async () => {
  let asked = 0
  server.use(http.get('*/api/v1/me/plans/plan/outlook', () => { asked++; return new HttpResponse(null, { status: 500 }) }))
  show()
  await waitFor(() => expect(asked).toBe(1))
  expect(screen.queryByRole('region')).toBeNull()
})
