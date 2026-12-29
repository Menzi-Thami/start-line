import type { Activity, RunAnalysis, Split } from '../lib/types'
import longRunFixture from './fixtures/activity-long-run.json' with { type: 'json' }

/** A synthetic half marathon: 20.3 of 21.1 km, quick to 13 km, then 75 s/km slower with no rise in heart rate. */
const base = longRunFixture as Activity
const splits: Split[] = Array.from({ length: 21 }, (_, i) => {
  const pace = i < 13 ? 285 : 360
  const km = i === 20 ? 0.3 : 1
  return { ...base.splits[0]!, number: i + 1, distanceKm: km, movingSeconds: pace * km, paceSecondsPerKm: pace, averageHeartRate: i < 13 ? 166 : 165, elevationChangeMetres: 1, isQuickest: i === 0, isHardest: i === 19 }
})

export const shortHalf: Activity = {
  ...base, id: 'synthetic-half', localDate: '2026-10-11', startedAt: '2026-10-11T05:00:00Z', distanceKm: 20.3, movingSeconds: 6333, elapsedSeconds: 6350,
  paceSecondsPerKm: 312, averageHeartRate: 166, splits, bestEfforts: [], shoe: null, rating: null,
  plan: { ...base.plan!, planName: 'Synthetic half', sessionType: 'Race', title: 'Race day', plannedKm: 21.1, actualKm: 20.3, actualPaceSecondsPerKm: 312, distanceDifferenceKm: -0.8,
    targetFastestSecondsPerKm: 300, targetSlowestSecondsPerKm: 300, goalPaceSecondsPerKm: 300, nextTitle: null, nextDate: null },
  source: { kind: 'Upload', viewUrl: null, recordedOnGarmin: false, cachedUntil: null, format: 'Fit', fileName: 'half.fit', fetchedAt: null, addedAt: '2026-10-11T09:00:00Z' },
  sessionAssessment: { purpose: 'Race', completion: 'PlannedVolumeRecorded', execution: 'SlowerThanGuide', confidence: 'Estimated', alignment: 'WholeRecording',
    observedPaceSecondsPerKm: 313, guideFastestSecondsPerKm: 300, guideSlowestSecondsPerKm: 300,
    stages: [{ number: 1, purpose: 'Work', observation: 'NotPaceAssessed', confidence: 'Estimated', limit: 'NotCompared' }] },
  workoutExecution: { stages: [{ number: 1, kind: 'Run', plannedMetres: 21_100, plannedSeconds: null, recordedMetres: 20_300, movingSeconds: 6333, elapsedSeconds: 6350, inTargetShare: null, paceSecondsPerKm: 312, fastestSecondsPerKm: 300, slowestSecondsPerKm: 300, coverage: 0.96 }] },
}

const section = (fromKm: number, toKm: number, paceSecondsPerKm: number, reading: 'Quicker' | 'Slower', offBySecondsPerKm: number) =>
  ({ fromKm, toKm, paceSecondsPerKm, reading, offBySecondsPerKm, heartRate: 166, climbMetres: 5 })

export const shortHalfAnalysis: RunAnalysis = {
  activityId: shortHalf.id,
  analysis: {
    purpose: 'Race', hasTarget: true,
    sections: [section(0, 5, 285, 'Quicker', 15), section(5, 10, 285, 'Quicker', 15), section(10, 15, 315, 'Slower', 15), section(15, 20, 360, 'Slower', 60), section(20, 20.3, 360, 'Slower', 60)],
    shift: { fromKm: 13, toKm: 20, beforePaceSecondsPerKm: 285, afterPaceSecondsPerKm: 360, slowerBySecondsPerKm: 75, heartRateBefore: 166, heartRateAfter: 165, climbPerKmBefore: 1, climbPerKmAfter: 1 },
    facts: [{ kind: 'StartedFast', tone: 'Watch', value: 15 }, { kind: 'SlowedDown', tone: 'Watch', value: 75 }],
    causes: [{ kind: 'Pacing', value: 15, other: null }, { kind: 'TiredLegs', value: 166, other: 165 }],
    unknowns: ['WeatherFuelAndSleep', 'RecentTraining', 'HowItFelt', 'RaceTarget'],
    goal: { kind: 'NotEnoughEvidence', predictedSeconds: null, effortDate: null, effortMetres: null, effortSeconds: null },
    previous: null,
    focus: ['RecoverFirst', 'StartSlower', 'RacePaceOnTiredLegs'],
  },
  race: { planId: 'synthetic-plan', raceDate: '2026-10-11', plannedKm: 21.1, coveredShare: 0.9621, goalSeconds: 6330, result: null },
  feedback: null,
  impact: { kind: 'PlanFinished' },
}
