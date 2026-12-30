import { expect, it } from 'vitest'
import type { DetectedRun } from '../../lib/types'
import { detectedLine, detectedType } from './detected-run'

const run = (overrides: Partial<DetectedRun>): DetectedRun => ({ type: 'Intervals', fitsPlan: true, workParts: 6, workKm: 6, workPaceSecondsPerKm: 280, ...overrides })

it('describes the work the recording shows', () => {
  expect(detectedLine(run({}), 'km')).toBe('Looks like intervals: 6 faster parts, 6 km at 4:40/km.')
  expect(detectedLine(run({ type: 'Tempo', workParts: 1, workKm: 8, workPaceSecondsPerKm: 320 }), 'km')).toBe('Looks like a tempo run: 8 km at 5:20/km.')
})

it('claims no type when the rules could not tell', () => {
  expect(detectedType(run({ type: 'Unclear' }))).toBeNull()
  expect(detectedType(null)).toBeNull()
})
