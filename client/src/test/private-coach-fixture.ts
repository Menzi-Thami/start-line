import type { PrivateCoachPilot, TrainingPlan } from '../lib/types'
import base from './fixtures/plan-5k.json' with { type: 'json' }

/** Constructed pilot evidence and session identities; no runner account or recording is used. */
export function privateCoachFixture(): PrivateCoachPilot {
  const plan = { ...base, isPrivate: true, category: 'TenK', goalTime: '01:00:00', goalPaceSecondsPerKm: 360,
    race: { ...base.race, name: 'Synthetic pilot race', distanceKm: 10 },
    weeks: base.weeks.map(week => ({ ...week, sessions: week.sessions.map(session => ({ ...session,
      prescriptionId: `synthetic-${session.date}`, targetRpe: session.type === 'Easy' ? 3 : 7,
    })) })),
  } as TrainingPlan
  return { planId: 'synthetic-pilot-plan', plan,
    consent: { assistantAccess: false, autoEase: false }, benchmarks: [{ id: 'synthetic-timed-result', date: '2026-10-17', distanceKm: 10, elapsedSeconds: 4050, effort: 9, kind: 'Benchmark' }], revisions: [],
    outlook: { status: 'Estimate', goalVerdict: 'Stretch', goalSeconds: 3600,
      centralSeconds: 4050, lowerSeconds: 3900, upperSeconds: 4200,
      confidence: 'Low', evidenceCount: 1, latestResultDate: '2026-10-17',
      summary: 'One recent hard benchmark supports a cautious estimate.',
      reasons: ['The planning range allows for limited timed evidence and race-day conditions.'],
    },
  }
}

/** Available-source snapshot only; never a real Strava activity or account. */
export function privateTrainingFixture(): NonNullable<PrivateCoachPilot['importedTraining']> {
  const cachedUntil = new Date(Date.now() + 86_400_000).toISOString()
  return {
    from: '2026-09-06', through: '2026-10-18', runs: 12, stravaRuns: 11, uploads: 1,
    distanceKm: 92, longestRunKm: 18, typicalWeeklyKm: 24, completeWeeks: 5, longRuns: 2,
    qualityRuns: 2, ratedRuns: 2, heartRateRuns: 8, medianEasyDriftPercent: null,
    advice: 'HoldIntensity', reasons: ['A recent session felt harder than its target. Meeting pace alone does not mean it was comfortable.'],
    weeks: [{ start: '2026-10-05', distanceKm: 24, runs: 3, complete: true }],
    recordings: [{ activityId: 'synthetic-recording', date: '2026-10-17', distanceKm: 5, elapsedSeconds: 1500,
      source: 'Strava', cachedUntil, recordedOnGarmin: true, viewUrl: 'https://www.strava.com/activities/1', used: false, trainingOnly: false, canConfirm: true, hasFeedback: false,
      effort: null, reason: 'Effort is unknown. Confirm only if this whole recording was a hard continuous effort.' }],
    expiresAt: cachedUntil, stravaStatus: 'Active',
  }
}
