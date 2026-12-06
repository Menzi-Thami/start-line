import { describe, expect, it } from 'vitest'
import type { Session } from '../../lib/types'
import { exportTcxWorkout, flattenWorkout } from './tcx-workout'

type Step = Session['steps'][number]
const segment = (kind: Step['kind'], distanceKm: number | null, durationSeconds: number | null): Step => ({
  kind, distanceKm, durationSeconds, zone: null, fastestSecondsPerKm: null,
  slowestSecondsPerKm: null, effort: null, times: 1, steps: [],
})
const session = (steps: Step[]): Session => ({
  date: '2026-11-03', type: 'Intervals', title: 'Intervals & <strides>', detail: '', purpose: '',
  distanceKm: 7, zone: null, exercises: [], steps, runWalk: null,
})

describe('structured TCX workout export', () => {
  it('expands nested repeats and preserves warmup/recovery order', () => {
    const repeat: Step = { ...segment('Repeat', null, null), times: 2,
      steps: [segment('Run', 0.4, null), segment('Recover', null, 90)] }
    const result = flattenWorkout([segment('WarmUp', null, 600), repeat, segment('CoolDown', 1, null)])
    expect(result.map(s => s.kind)).toEqual(['WarmUp', 'Run', 'Recover', 'Run', 'Recover', 'CoolDown'])
    const tcx = exportTcxWorkout(session([segment('WarmUp', null, 600), repeat]))
    expect(tcx).toContain('<Seconds>600</Seconds>')
    expect(tcx.match(/<Meters>400<\/Meters>/g)).toHaveLength(2)
    expect(tcx.match(/<Seconds>90<\/Seconds>/g)).toHaveLength(2)
    expect(tcx).toContain('<Workout Sport="Running">')
    expect(tcx).toContain('Intervals &amp; &lt;strides&gt;')
  })

  it('preserves pace guidance as escaped notes without claiming device pace targeting', () => {
    const run = { ...segment('Run', 1, null), fastestSecondsPerKm: 275, slowestSecondsPerKm: 310, effort: 'controlled <tempo> & smooth' }
    const tcx = exportTcxWorkout(session([run]))
    expect(tcx).toContain('pace 4:35–5:10/km')
    expect(tcx).toContain('controlled &lt;tempo&gt; &amp; smooth')
    expect(tcx).toContain('<Target xsi:type="None_t"/>')
  })

  it('keeps an effort-only benchmark unpaced while preserving its exact distance and surrounding easy guidance', () => {
    const easy = { fastestSecondsPerKm: 375, slowestSecondsPerKm: 415 }
    const steps: Step[] = [
      { ...segment('WarmUp', 2, null), ...easy },
      { ...segment('Run', 5, null), zone: 'Interval', effort: 'Benchmark: Hard and evenly paced; record elapsed time.' },
      { ...segment('CoolDown', 1, null), ...easy },
    ]
    const workout = { ...session(steps), title: 'Synthetic fitness benchmark', distanceKm: 8, zone: 'Interval' as const }

    const flat = flattenWorkout(workout.steps)
    expect(flat[1]).toMatchObject({ distanceKm: 5, durationSeconds: null, fastestSecondsPerKm: null, slowestSecondsPerKm: null })
    const document = new DOMParser().parseFromString(exportTcxWorkout(workout), 'application/xml')
    expect(document.querySelector('parsererror')).toBeNull()
    const exported = Array.from(document.getElementsByTagName('Step'))
    expect(exported.map(node => node.getElementsByTagName('Meters')[0]?.textContent)).toEqual(['2000', '5000', '1000'])
    expect(exported[1]!.getElementsByTagName('Target')[0]!.getAttribute('xsi:type')).toBe('None_t')
    const notes = document.getElementsByTagName('Notes')[0]!.textContent!
    expect(notes).toContain('1. WarmUp · pace 6:15–6:55/km')
    expect(notes).toContain('2. Run: Benchmark: Hard and evenly paced; record elapsed time.')
    expect(notes).not.toContain('2. Run · pace')
    expect(notes).toContain('3. CoolDown · pace 6:15–6:55/km')
  })

  it('rejects empty and unbounded prescriptions rather than exporting garbage', () => {
    expect(() => exportTcxWorkout(session([]))).toThrow()
    expect(() => flattenWorkout([segment('Run', null, null)])).toThrow()
    expect(() => exportTcxWorkout(session([segment('Run', 0.0001, null)]))).toThrow('too short')
    expect(() => exportTcxWorkout(session([segment('Run', null, 0.1)]))).toThrow('too short')
    expect(() => flattenWorkout([{ ...segment('Repeat', null, null), times: 0, steps: [segment('Run', 1, null)] }])).toThrow()
    expect(() => flattenWorkout([{ ...segment('Repeat', null, null), times: 101, steps: [segment('Run', 1, null)] }])).toThrow()
    expect(() => flattenWorkout([segment('Run', 1, null), segment('Run', 1, null)], 1)).toThrow()
  })
})
