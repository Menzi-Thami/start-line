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
