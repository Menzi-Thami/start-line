import { render, screen } from '@testing-library/react'
import { expect, it } from 'vitest'
import type { SessionType } from '../../lib/types'
import { RunTypeTag } from './RunTypeTag'
import { runType } from './run-type'

it.each<[SessionType, string | undefined, string, string]>([
  ['LongRun', 'Long run 17 km, steady', 'long', 'Easy long run'],
  ['LongRunRacePace', 'Race rehearsal', 'long', 'Long run + race pace'],
  ['Tempo', 'Tempo 25 min', 'tempo', 'Tempo'],
  ['CruiseIntervals', 'Threshold 3 x 8 min', 'tempo', 'Threshold'],
  ['Intervals', 'Speed 4 x 1 km', 'speed', 'Intervals'],
  ['Intervals', 'Norwegian 4x4', 'speed', 'Norwegian 4x4'],
  ['Intervals', '4 × 4 min hard', 'speed', 'Norwegian 4x4'],
  ['Intervals', '4 x 400 m', 'speed', 'Intervals'],
  ['Intervals', '4 x 4 km', 'speed', 'Intervals'],
  ['Tempo', '10 km time trial', 'race', 'Time trial'],
  ['Strength', undefined, 'gym', 'Gym'],
])('%s "%s" is a %s run called %s', (type, title, family, label) => {
  expect(runType({ type, title })).toEqual({ family, label })
})

it('names the type in words, not only in colour', () => {
  render(<RunTypeTag session={{ type: 'Recovery' }} />)
  expect(screen.getByText('Recovery')).toBeVisible()
})
