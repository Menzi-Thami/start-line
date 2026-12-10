import { render, screen } from '@testing-library/react'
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
  it('does not invent a pass/fail verdict for inferred repetitions or old API responses', () => {
    render(<WorkoutStages units="km" execution={{ stages: [effort(1, 260), recovery(2), effort(3, 600)] }} />)
    expect(screen.queryByText('Target missed')).not.toBeInTheDocument()
    expect(screen.queryByText(/on target pace|parts done|Too slow|Too fast/)).not.toBeInTheDocument()
    expect(screen.getAllByText('Not pace-assessed')).toHaveLength(3)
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
    expect(screen.getAllByText('Not pace-assessed')).toHaveLength(12)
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
    expect(screen.getAllByText(/guide 5:35–5:50\/km · estimated/)).toHaveLength(3)
    expect(screen.getByText('Within guide')).toHaveClass('is-good')
    expect(screen.getByText('Slower than guide')).toHaveClass('is-warn')
    expect(screen.getByText('Faster than guide')).toHaveClass('is-warn')
    expect(screen.getAllByText('Not pace-assessed')).toHaveLength(2)
    for (const label of screen.getAllByText('Not pace-assessed')) expect(label).toHaveClass('is-plain')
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
    expect(screen.getAllByText(/guide .*\/mi/)).toHaveLength(2)
    expect(screen.queryByText(/estimated$/)).not.toBeInTheDocument()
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
