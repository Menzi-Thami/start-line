import { expect, it } from 'vitest'
import { distanceGap, paceGap, raceBlocks } from './race-review'

const splits = Array.from({ length: 21 }, (_, i) => ({
  number: i + 1, distanceKm: i === 20 ? 0.3 : 1, paceSecondsPerKm: i === 20 ? 900 : i >= 15 ? 400 : 320,
  averageHeartRate: i === 0 ? null : 150, elevationChangeMetres: 2,
}))

it('compares the numbers shown in both unit systems', () => {
  expect(distanceGap(20.26, 21.14, 1)).toBe(-0.8)
  expect(distanceGap(20.26, 21.14, 1.609344)).toBe(-0.5)
  expect(paceGap(374, 299, 299, 1)).toBe(75)
  expect(paceGap(300, 299, 305, 1)).toBe(0)
  expect(paceGap(300, null, null, 1)).toBeNull()
})

it('leaves a partial finish out and withholds incomplete heart rate', () => {
  const blocks = raceBlocks(splits, 20.3)
  expect(blocks.length).toBe(4)
  expect(blocks[0].hr).toBeNull()
  expect(blocks[3].pace).toBe(400)
  expect(blocks[3].elevation).toBe(10)
})

it('withholds a comparison for missing or broken data', () => {
  expect(raceBlocks(splits.slice(1), 19.3).length).toBe(0)
  expect(raceBlocks(splits, 22).length).toBe(0)
  expect(raceBlocks([], 20).length).toBe(0)
})
