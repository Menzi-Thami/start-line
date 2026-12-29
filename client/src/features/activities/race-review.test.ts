import { expect, it } from 'vitest'
import { distanceGap, paceBy, paceGap, parseFinish, rangeGap } from './race-review'

it('measures gaps from the numbers on screen in both units', () => {
  expect(distanceGap(20.26, 21.14, 'km')).toBe(-0.8)
  expect(distanceGap(20.26, 21.14, 'mi')).toBe(-0.5)
  expect(distanceGap(21.12, 21.1, 'km')).toBe(0)
  expect(paceGap(374.4, 298.6, 'km')).toBe(75)
  expect(rangeGap(374, 299, 299, 'km')).toBe(75)
  expect(rangeGap(300, 299, 305, 'km')).toBe(0)
  expect(rangeGap(300, null, null, 'km')).toBeNull()
})

it('writes a pace gap the way runners say it', () => {
  expect(paceBy(-12, 'km')).toBe('12 s/km')
  expect(paceBy(75, 'mi')).toBe('1:15/mi')
})

it('reads a typed finish time and refuses anything else', () => {
  expect(parseFinish('1:52:30')).toBe(6750)
  expect(parseFinish(' 48:05 ')).toBe(2885)
  for (const text of ['', '1:75:00', '48:75', '0:30', 'two hours', '1.52.30']) expect(parseFinish(text)).toBeNull()
})
