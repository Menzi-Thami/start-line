import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import type { SessionAssessment, WorkoutExecution } from '../../lib/types'
import { WorkoutStages } from './WorkoutStages'
import { SessionAssessmentCard } from './SessionAssessmentCard'

type Stage = WorkoutExecution['stages'][number]
type StageAssessment = SessionAssessment['stages'][number]
const effort = (number: number, pace: number, coverage = 1): Stage => ({ number, kind: 'Run', plannedMetres: 1000, plannedSeconds: null, recordedMetres: 1000 * coverage, movingSeconds: pace * coverage, elapsedSeconds: pace * coverage, coverage, paceSecondsPerKm: pace, fastestSecondsPerKm: 290, slowestSecondsPerKm: 310, inTargetShare: .8 })
const recovery = (number: number): Stage => ({ number, kind: 'Recover', plannedMetres: null, plannedSeconds: 60, recordedMetres: 100, movingSeconds: 60, elapsedSeconds: 60, coverage: 1, paceSecondsPerKm: 600, fastestSecondsPerKm: 400, slowestSecondsPerKm: 450, inTargetShare: 0 })
const assessment = (patch: Partial<SessionAssessment> = {}): SessionAssessment => ({
  purpose: 'EasyWithStrides', completion: 'PlannedVolumeRecorded', execution: 'WithinGuide',
  confidence: 'Estimated', alignment: 'Inferred', observedPaceSecondsPerKm: 438,
  guideFastestSecondsPerKm: 420, guideSlowestSecondsPerKm: 480, stages: [], ...patch,
})

describe('session-specific workout evidence', () => {
  it('does not invent a pass/fail verdict for inferred repetitions or old API responses', async () => {
    render(<WorkoutStages units="km" execution={{ stages: [effort(1, 260), recovery(2), effort(3, 600)] }} />)
    expect(screen.queryByText('Target missed')).not.toBeInTheDocument()
    expect(screen.queryByText(/on target pace|parts done|Too slow|Too fast/)).not.toBeInTheDocument()
    expect(screen.getAllByText('Not pace-assessed')).toHaveLength(2)
    expect(screen.getByText('Walk or jog')).toBeVisible()
    expect(screen.queryByRole('img', { name: /window pace/ })).not.toBeInTheDocument()
    await userEvent.click(screen.getByText('About these pace windows'))
    expect(screen.getByText(/not confirmed repetitions/)).toBeVisible()
  })

  it('shows window coverage honestly without treating coverage as rep completion', () => {
    render(<WorkoutStages units="km" execution={{ stages: [effort(1, 300), effort(2, 300, .5), { ...effort(3, 300, 0), paceSecondsPerKm: null }] }} />)
    expect(screen.getByRole('img', { name: 'Recording covers this window' })).toBeInTheDocument()
    expect(screen.getByRole('img', { name: 'Recording partly covers this window' })).toBeInTheDocument()
    expect(screen.getByRole('img', { name: 'No recording in this window' })).toBeInTheDocument()
    expect(screen.getByText(/50% of window recorded/)).toBeVisible()
    expect(screen.getByText('Not enough data')).toBeVisible()
    expect(screen.queryByText('Not run')).not.toBeInTheDocument()
  })

  it('keeps a long easy section separate from six uncertain short strides and recoveries', () => {
    const stages: Stage[] = [{ ...effort(1, 438), plannedMetres: 3700, recordedMetres: 3700, movingSeconds: 1620 }]
    const scored: SessionAssessment['stages'] = [{ number: 1, purpose: 'Main', observation: 'WithinGuide', confidence: 'Estimated' }]
    for (let i = 0; i < 6; i++) {
      const number = 2 + i * 2
      stages.push({ ...effort(number, 227 + i * 40), plannedMetres: null, plannedSeconds: 20, movingSeconds: 20 }, recovery(number + 1))
      scored.push({ number, purpose: 'Stride', observation: 'NotPaceAssessed', confidence: 'Estimated' },
        { number: number + 1, purpose: 'Recovery', observation: 'NotPaceAssessed', confidence: 'Estimated' })
    }
    render(<><SessionAssessmentCard assessment={assessment({ stages: scored })} units="km" /><WorkoutStages units="km" assessment={assessment({ stages: scored })} execution={{ stages }} /></>)
    expect(screen.getByText('Within the pace guide')).toBeVisible()
    expect(screen.getByText('Planned volume recorded')).toBeVisible()
    expect(screen.getAllByText('Stride')).toHaveLength(6)
    expect(screen.getAllByText('Relaxed effort')).toHaveLength(6)
    expect(screen.getAllByText('Walk or jog')).toHaveLength(6)
    expect(screen.queryByText('Not pace-assessed')).not.toBeInTheDocument()
    expect(screen.queryByRole('img', { name: /window pace/ })).not.toBeInTheDocument()
    expect(screen.queryByText('Target missed')).not.toBeInTheDocument()
    expect(screen.queryByText('4/13')).not.toBeInTheDocument()
  })

  it.each(['Hills', 'Intervals', 'Progression', 'Race'] as const)('keeps %s uncertainty distinct from completion', purpose => {
    render(<SessionAssessmentCard assessment={assessment({ purpose, execution: 'NotAssessed', confidence: 'Unknown', alignment: 'Unavailable' })} units="km" />)
    expect(screen.getByText('Planned volume recorded')).toBeVisible()
    expect(screen.getByText('Not assessed')).toBeVisible()
    expect(screen.getByText('Not enough data')).toBeVisible()
    expect(screen.queryByText(/Workout hit|Target missed/)).not.toBeInTheDocument()
  })

  it('explains easy effort without praising a slower pace as proof that the run was easy', () => {
    render(<SessionAssessmentCard assessment={assessment({ purpose: 'Easy', execution: 'NeedsRunnerCheck' })} units="mi" />)
    expect(screen.getByText('Check how it felt')).toBeVisible()
    expect(screen.getByText(/check your breathing and how it felt/)).toBeVisible()
    expect(screen.getByText(/Observed pace.*\/mi/)).toBeVisible()
    expect(screen.queryByText(/kept easy|Workout hit/)).not.toBeInTheDocument()
  })

  it('shows each sustained work rep against its frozen guide as an estimate, keeping recovery ungraded', () => {
    const timed = (number: number, pace: number): Stage => ({ ...effort(number, pace), plannedMetres: null, plannedSeconds: 480, recordedMetres: 480 * 1000 / pace, movingSeconds: 480, fastestSecondsPerKm: 335, slowestSecondsPerKm: 350 })
    const stages = [timed(1, 342), recovery(2), timed(3, 380), recovery(4), timed(5, 308)]
    const work = (number: number, observation: StageAssessment['observation']): StageAssessment => ({ number, purpose: 'Work', observation, confidence: 'Estimated', limit: 'None' })
    const rest = (number: number): StageAssessment => ({ number, purpose: 'Recovery', observation: 'NotPaceAssessed', confidence: 'Estimated', limit: 'SupportingPart' })
    const scored = [work(1, 'WithinGuide'), rest(2), work(3, 'SlowerThanGuide'), rest(4), work(5, 'FasterThanGuide')]
    render(<WorkoutStages units="km" assessment={assessment({ purpose: 'Threshold', execution: 'NeedsRunnerCheck', stages: scored })} execution={{ stages }} />)
    expect(screen.getAllByText('5:35–5:50/km')).toHaveLength(3)
    expect(screen.getByText('On pace').closest('.workout-stage-verdict')).toHaveClass('is-good')
    expect(screen.getByText('Slower than planned').closest('.workout-stage-verdict')).toHaveClass('is-warn')
    expect(screen.getByText('Faster than planned').closest('.workout-stage-verdict')).toHaveClass('is-warn')
    expect(screen.getAllByText('Walk or jog')).toHaveLength(2)
    expect(screen.getAllByRole('img', { name: /Estimated window pace/ })).toHaveLength(3)
    const rows = Array.from(document.querySelectorAll('.is-work'))
    const positions = rows.map(row => ({
      dot: parseFloat((row.querySelector('.workout-pace-dot') as HTMLElement).style.left),
      band: parseFloat((row.querySelector('.workout-pace-band') as HTMLElement).style.left),
      width: parseFloat((row.querySelector('.workout-pace-band') as HTMLElement).style.width),
    }))
    expect(positions[0]!.dot).toBeGreaterThanOrEqual(positions[0]!.band)
    expect(positions[0]!.dot).toBeLessThanOrEqual(positions[0]!.band + positions[0]!.width)
    expect(positions[1]!.dot).toBeLessThan(positions[1]!.band)
    expect(positions[2]!.dot).toBeGreaterThan(positions[2]!.band + positions[2]!.width)
    expect(screen.queryByText(/Target missed|Too slow|Too fast/)).not.toBeInTheDocument()
  })

  it('explains why a work rep was not compared and still shows its target', () => {
    const stages = [{ ...effort(1, 300), plannedMetres: 400, recordedMetres: 400, movingSeconds: 120 }, recovery(2), effort(3, 300)]
    const scored: StageAssessment[] = [
      { number: 1, purpose: 'Work', observation: 'NotPaceAssessed', confidence: 'Estimated', limit: 'ShortEffort' },
      { number: 2, purpose: 'Recovery', observation: 'NotPaceAssessed', confidence: 'Estimated', limit: 'SupportingPart' },
      { number: 3, purpose: 'Work', observation: 'NotPaceAssessed', confidence: 'Estimated', limit: 'EffortOnly' }]
    render(<WorkoutStages units="mi" assessment={assessment({ purpose: 'Intervals', execution: 'NeedsRunnerCheck', stages: scored })} execution={{ stages }} />)
    expect(screen.getByText('Too short to compare')).toBeVisible()
    expect(screen.getByText('Judged by effort')).toBeVisible()
    expect(screen.getAllByText(/7:47–8:19\/mi/)).toHaveLength(2)
    expect(screen.queryByText(/estimated$/)).not.toBeInTheDocument()
  })

  it('explains accepted tolerance without drawing a false in-range marker', async () => {
    const stages = [effort(1, 285)]
    const scored: StageAssessment[] = [{ number: 1, purpose: 'Work', observation: 'WithinGuide', confidence: 'Estimated', limit: 'None' }]
    const { rerender } = render(<WorkoutStages units="km" assessment={assessment({ purpose: 'Threshold', stages: scored })} execution={{ stages }} />)
    expect(screen.getByText('Near pace')).toBeVisible()
    expect(screen.queryByText('On pace')).not.toBeInTheDocument()
    expect(screen.getByText('4:50–5:10/km')).toBeVisible()
    const position = (document.querySelector('.workout-pace-dot') as HTMLElement).style.left
    await userEvent.click(screen.getByText('About these pace windows'))
    expect(screen.getByText(/within its assessment tolerance/)).toBeVisible()
    rerender(<WorkoutStages units="mi" assessment={assessment({ purpose: 'Threshold', stages: scored })} execution={{ stages }} />)
    expect((document.querySelector('.workout-pace-dot') as HTMLElement).style.left).toBe(position)
    expect(screen.getByRole('img', { name: /Estimated window pace.*\/mi/ })).toBeInTheDocument()
  })

  it.each([null, Number.NaN, 0])('does not create a work gauge for missing or invalid observed pace %s', pace => {
    const stages = [{ ...effort(1, 300), paceSecondsPerKm: pace }]
    const scored: StageAssessment[] = [{ number: 1, purpose: 'Work', observation: 'WithinGuide', confidence: 'Estimated', limit: 'None' }]
    render(<WorkoutStages units="km" assessment={assessment({ stages: scored })} execution={{ stages }} />)
    expect(screen.queryByRole('img', { name: /window pace/ })).not.toBeInTheDocument()
    expect(screen.queryByText('On pace')).not.toBeInTheDocument()
    expect(screen.getByText('Not enough data')).toBeVisible()
  })

  it('says when the recording has no stage detail', () => {
    render(<WorkoutStages units="mi" />)
    expect(screen.getByText(/can’t be split into the workout’s parts/)).toBeVisible()
  })

  it('labels a race elapsed reference separately from moving pace and official results', () => {
    render(<SessionAssessmentCard assessment={assessment({ purpose: 'Race', alignment: 'WholeRecording' })} units="km" />)
    expect(screen.getByText(/Elapsed average pace, including stops/)).toBeVisible()
    expect(screen.getByText(/does not establish an official finish result/)).toBeVisible()
    expect(screen.queryByText(/estimated section/)).not.toBeInTheDocument()
  })
})
