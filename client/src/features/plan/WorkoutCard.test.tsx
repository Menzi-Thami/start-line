import { render, screen, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import type { Session, SessionStep } from '../../lib/types'
import { WorkoutCard } from './WorkoutCard'
import { workoutView } from './workout-model'

const step = (overrides: Partial<SessionStep>): SessionStep => ({
  kind: 'Run', distanceKm: null, durationSeconds: null, zone: null, fastestSecondsPerKm: null, slowestSecondsPerKm: null, effort: null, times: 1, steps: [],
  ...overrides,
})
const easy = { zone: 'Easy' as const, fastestSecondsPerKm: 375, slowestSecondsPerKm: 415 }

const session = (overrides: Partial<Session>): Session => ({
  date: '2026-12-08', type: 'Easy', title: 'Easy run', detail: 'Conversational effort.', purpose: 'Builds your base.', distanceKm: 8, zone: 'Easy',
  exercises: [], steps: [], ...overrides,
} as Session)

// The handover's synthetic fixture: 3 × 6 min tempo, 2 min jogs, 2 km warm-up and a 3,576 m cool-down.
const tempo = session({
  type: 'Tempo', title: '3 × 6 min Tempo', zone: 'Tempo', distanceKm: 10, targetRpe: 7,
  detail: 'Warm up 2 km, then 3 × 6 min at tempo pace with 2 min easy jog, then cool down. Controlled threshold, never all-out.',
  purpose: 'Raises the pace you can hold.',
  steps: [
    step({ kind: 'WarmUp', distanceKm: 2, ...easy }),
    step({ kind: 'Repeat', times: 3, steps: [
      step({ durationSeconds: 360, zone: 'Tempo', fastestSecondsPerKm: 300, slowestSecondsPerKm: 315 }),
      step({ kind: 'Recover', durationSeconds: 120, effort: 'Easy jog', ...easy }),
    ] }),
    step({ kind: 'CoolDown', distanceKm: 3.576, ...easy }),
  ],
})

describe('a workout at a glance', () => {
  it('shows the tempo fixture once: estimate, tempo pace, stages and its repeat', () => {
    render(<WorkoutCard session={tempo} units="km" />)

    expect(screen.getAllByText('3 × 6 min Tempo')).toHaveLength(1)
    expect(screen.getByText('~10 km')).toBeInTheDocument()
    expect(screen.getByText('Estimated distance')).toBeInTheDocument()
    // The work pace is labelled as tempo pace, never as the pace for the whole run.
    expect(screen.getByText('5:00–5:15')).toBeInTheDocument()
    expect(screen.getByText('Tempo pace /km')).toBeInTheDocument()

    const stages = screen.getByRole('list', { name: '3 × 6 min Tempo stages' })
    const rows = within(stages).getAllByRole('listitem')
    expect(rows[0]).toHaveTextContent(/^Warm-up2 km6:15–6:55\/km$/)
    expect(rows[1]).toHaveTextContent('Tempo intervals × 3, 3 times')
    expect(within(rows[1]!).getByText('6 min')).toBeInTheDocument()
    expect(within(rows[1]!).getByText('5:00–5:15/km')).toBeInTheDocument()
    expect(within(rows[1]!).getByText('Easy jog')).toBeInTheDocument()
    expect(within(rows[1]!).getByText('2 min')).toBeInTheDocument()
    expect(screen.getByText('Cool-down').closest('li')).toHaveTextContent('3.6 km')
    expect(screen.getByText('Target effort 7/10')).toBeInTheDocument()
    // The plan's own words, including its safety cue, stay one tap away and are said once.
    const notes = screen.getByText('Workout notes').closest('details')!
    expect(notes).not.toHaveAttribute('open')
    expect(notes).toHaveTextContent('never all-out')
    expect(notes).toHaveTextContent('Why: Raises the pace you can hold.')
    expect(screen.getAllByText(/never all-out/)).toHaveLength(1)
  })

  it('works in miles, with paces per mile', () => {
    render(<WorkoutCard session={tempo} units="mi" />)

    expect(screen.getByText('~6 mi')).toBeInTheDocument()
    expect(screen.getByText('Tempo pace /mi')).toBeInTheDocument()
    expect(screen.getByText('8:03–8:27')).toBeInTheDocument()
    expect(screen.getByText('Warm-up').closest('li')).toHaveTextContent('1.2 mi')
  })

  it('keeps a plain run plain: no chart, no stage list, its own words as the cue', () => {
    const plain = session({ steps: [step({ distanceKm: 8, ...easy })] })
    const { container } = render(<WorkoutCard session={plain} units="km" />)

    expect(screen.getByText('8 km')).toBeInTheDocument()
    expect(screen.getByText('Distance')).toBeInTheDocument()
    expect(screen.getByText('Easy pace /km')).toBeInTheDocument()
    expect(screen.queryByRole('list')).not.toBeInTheDocument()
    expect(container.querySelector('.workout-profile')).toBeNull()
    expect(screen.getByText('Conversational effort.')).toBeInTheDocument()
  })

  it('shows an older saved plan without steps by its zone pace and words, inventing no intervals', () => {
    const legacy = session({ type: 'Intervals', title: 'Intervals', zone: 'Interval', detail: '5 × 800 m hard with 90 s jog.', steps: [] })
    render(<WorkoutCard session={legacy} units="km" pace={{ zone: 'Interval', fastestSecondsPerKm: 280, slowestSecondsPerKm: 290 }} />)

    expect(screen.getByText('5 × 800 m hard with 90 s jog.')).toBeInTheDocument()
    expect(screen.getByText('Interval pace /km')).toBeInTheDocument()
    expect(screen.queryByRole('list')).not.toBeInTheDocument()
  })

  it('writes a plain run’s cue in the runner’s units, matching the distance beside it', () => {
    const run = session({ type: 'Tempo', title: 'Tempo', zone: 'Tempo', distanceKm: 6, steps: [], detail: 'Target effort 7/10. Run 6 km at 5:00–5:20/km.' })
    render(<WorkoutCard session={run} units="mi" />)

    expect(screen.getByText('Target effort 7/10. Run 3.7 mi at 8:03–8:35/mi.')).toBeInTheDocument()
    expect(screen.queryByText(/km/)).not.toBeInTheDocument()
  })

  it('gives hills no invented pace, keeps how they feel and says the chart is not to scale', () => {
    const hills = session({ type: 'Hills', title: 'Hill repeats', zone: 'Interval', steps: [
      step({ kind: 'WarmUp', distanceKm: 2, ...easy }),
      step({ kind: 'Repeat', times: 8, steps: [
        step({ durationSeconds: 60, zone: 'Interval', effort: 'Uphill, hard but controlled' }),
        step({ kind: 'Recover', effort: 'Jog back down' }),
      ] }),
    ] })
    render(<WorkoutCard session={hills} units="km" />)

    expect(screen.queryByText(/pace \/km/)).not.toBeInTheDocument()
    expect(screen.getByText('Hill reps', { exact: false })).toBeInTheDocument()
    expect(screen.getByText('Uphill, hard but controlled')).toBeInTheDocument()
    expect(screen.getByText('Jog back down')).toBeInTheDocument()
    expect(screen.getByText('Stages in order, not to scale')).toBeInTheDocument()
  })

  it('shows a continuous benchmark by effort without inventing an interval pace target', () => {
    const benchmark = session({ type: 'Intervals', title: 'Synthetic fitness benchmark', zone: 'Interval', distanceKm: 8, targetRpe: 8,
      detail: 'Record elapsed time for the continuous benchmark block, including any stops.',
      steps: [
        step({ kind: 'WarmUp', distanceKm: 2, ...easy }),
        step({ distanceKm: 5, zone: 'Interval', effort: 'Benchmark: Hard, evenly paced effort; record elapsed time.' }),
        step({ kind: 'CoolDown', distanceKm: 1, ...easy }),
      ],
    })
    // An ordinary API JSON round trip must retain the missing target; the weekly zone is not its target.
    render(<WorkoutCard session={JSON.parse(JSON.stringify(benchmark)) as Session} units="km"
      pace={{ zone: 'Interval', fastestSecondsPerKm: 280, slowestSecondsPerKm: 290 }} />)

    expect(screen.getByText('8 km')).toBeInTheDocument()
    expect(screen.queryByText('Estimated distance')).not.toBeInTheDocument()
    expect(screen.queryByText('Interval pace /km')).not.toBeInTheDocument()
    expect(screen.queryByText('4:40–4:50')).not.toBeInTheDocument()
    const work = screen.getByText('Benchmark').closest('li')!
    expect(work).toHaveTextContent('5 km')
    expect(work).toHaveTextContent('Hard, evenly paced effort; record elapsed time.')
    expect(work).not.toHaveTextContent('/km')
    expect(screen.getByText('Warm-up').closest('li')).toHaveTextContent('2 km6:15–6:55/km')
    expect(screen.getByText('Cool-down').closest('li')).toHaveTextContent('1 km6:15–6:55/km')
    expect(screen.getByText('Target effort 8/10')).toBeInTheDocument()
    expect(screen.getByText('Stages in order, not to scale')).toBeInTheDocument()
  })

  it('names strides and their walk back, and shows run/walk on long runs', () => {
    const strides = session({ type: 'EasyWithStrides', title: 'Easy run + strides', steps: [
      step({ distanceKm: 6, ...easy }),
      step({ kind: 'Repeat', times: 6, steps: [
        step({ durationSeconds: 20, zone: 'Interval', fastestSecondsPerKm: 270, slowestSecondsPerKm: 270, effort: 'Stride: quick and relaxed' }),
        step({ kind: 'Recover', durationSeconds: 60, effort: 'Walk back' }),
      ] }),
    ], runWalk: { runSeconds: 240, walkSeconds: 30 } })
    render(<WorkoutCard session={strides} units="km" />)

    expect(screen.getByText(/^Strides/)).toBeInTheDocument()
    expect(screen.getByText('Stride')).toBeInTheDocument()
    expect(screen.getByText('4:30/km · quick and relaxed')).toBeInTheDocument()
    expect(screen.getByText('Walk back')).toBeInTheDocument()
    expect(screen.getByText(/Run 4:00 · Walk 0:30/)).toBeInTheDocument()
  })

  it('sizes the profile by time and keeps a distance-only run exact', () => {
    const view = workoutView(tempo, 'km')
    expect(view.profile?.toScale).toBe(true)
    // Warm-up, three reps and jogs, cool-down; the reps are the tallest bars.
    expect(view.profile?.bars.map(bar => bar.intensity)).toEqual(['easy', 'work', 'easy', 'work', 'easy', 'work', 'easy', 'easy'])
    const shares = view.profile!.bars.map(bar => bar.share)
    expect(shares.reduce((a, b) => a + b, 0)).toBeCloseTo(1)
    expect(shares[1]! / shares[2]!).toBeCloseTo(3)

    const fastFinish = session({ type: 'LongRunFastFinish', title: 'Fast-finish long run', zone: 'LongRun', distanceKm: 16, steps: [
      step({ distanceKm: 13, zone: 'LongRun', fastestSecondsPerKm: 400, slowestSecondsPerKm: 430 }),
      step({ distanceKm: 3, zone: 'Race', fastestSecondsPerKm: 330, slowestSecondsPerKm: 330 }),
    ] })
    const long = workoutView(fastFinish, 'km')
    expect(long.total?.value).toBe('16 km')
    expect(long.workPace).toEqual({ value: '5:30', label: 'Race pace /km' })
  })
})
