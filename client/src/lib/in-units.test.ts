import { describe, expect, it } from 'vitest'
import { inUnits } from './format'

describe('inUnits', () => {
  it('leaves kilometre notes as written', () => {
    const note = 'Target effort 7/10. Run 6 km at 5:00–5:20/km.'
    expect(inUnits(note, 'km')).toBe(note)
  })

  it('converts distances and pace ranges for a miles runner', () => {
    expect(inUnits('Target effort 7/10. Run 6 km at 5:00–5:20/km.', 'mi')).toBe('Target effort 7/10. Run 3.7 mi at 8:03–8:35/mi.')
  })

  it('converts single paces, decimal distances and repeats', () => {
    expect(inUnits('Warm up 2.5 km at 6:15/km, then 3 × 1 km at goal pace', 'mi')).toBe('Warm up 1.6 mi at 10:04/mi, then 3 × 0.6 mi at goal pace')
  })

  it('leaves metres, minutes and words alone', () => {
    const note = '6 × 400 m with 90 s jog. Take walk breaks from the first kilometre.'
    expect(inUnits(note, 'mi')).toBe(note)
  })
})
