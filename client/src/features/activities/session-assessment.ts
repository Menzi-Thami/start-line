import type { SessionAssessment } from '../../lib/types'

export const PURPOSE: Record<SessionAssessment['purpose'], string> = {
  Easy: 'Easy running', EasyWithStrides: 'Easy run + strides', LongRun: 'Long run', Steady: 'Steady running',
  Threshold: 'Tempo / threshold', RacePace: 'Race-pace work', Intervals: 'Intervals', Hills: 'Hills',
  Progression: 'Progression run', Race: 'Race', Unstructured: 'Unstructured run',
}

export const COMPLETION: Record<SessionAssessment['completion'], string> = {
  PlannedVolumeRecorded: 'Planned volume recorded', ShorterThanPlanned: 'Less than planned', Unknown: 'Not assessed',
}

export const EXECUTION: Record<SessionAssessment['execution'], string> = {
  WithinGuide: 'Within the pace guide', AboveEasyGuide: 'Above the easy pace guide',
  FasterThanGuide: 'Faster than the pace guide', SlowerThanGuide: 'Slower than the pace guide',
  NeedsRunnerCheck: 'Check how it felt', NotAssessed: 'Not assessed',
}

export const CONFIDENCE: Record<SessionAssessment['confidence'], string> = {
  Recorded: 'Recorded', Estimated: 'Estimated', Unknown: 'Not enough data',
}

/** Explain the session's purpose without treating a watch measurement as the runner's effort answer. */
export function assessmentAdvice(assessment: SessionAssessment): string {
  switch (assessment.purpose) {
    case 'Easy': return 'The aim is relaxed, conversational running. A slower pace can be appropriate; check your breathing and how it felt.'
    case 'LongRun': return 'The aim is the planned distance or duration at the intended effort. Keep easy sections conversational; any prescribed faster work is assessed separately in the estimated windows.'
    case 'EasyWithStrides': return 'The easy running is the main session. Keep strides smooth and relaxed, with full walking or jogging recovery. Short strides and recovery pace are not graded.'
    case 'Hills': return 'Judge the climbs by effort and the prescribed work. Flat-road pace does not measure hill effort.'
    case 'Intervals': return 'The work repetitions and prescribed recovery time matter. Each sustained repetition is compared with its guide as an estimate; that cannot confirm the repetition itself. Short efforts and recovery pace are not graded.'
    case 'Progression': return 'The aim is a controlled increase through the planned stages. A faster finish alone does not establish that each stage was followed.'
    case 'Threshold': return 'The aim is sustained, controlled work. The pace guide describes each work section; faster is not better here, and warm-up and recovery pace are not graded.'
    case 'RacePace': return 'Compare sustained race-pace work with its guide. Recovery and easy sections are separate from the work.'
    case 'Steady': return 'The aim is controlled, sustained running. Consider conditions and effort alongside the pace guide.'
    case 'Race': return 'Recorded distance and time describe this race recording. Your confirmed finish result and goal remain separate.'
    default: return 'This recording has no reliable session-specific target to assess.'
  }
}

export function alignmentAdvice(assessment: SessionAssessment): string {
  if (assessment.purpose === 'Race' && assessment.alignment === 'WholeRecording')
    return 'This observation uses recorded elapsed time, including stops. It does not establish an official finish result.'
  switch (assessment.alignment) {
    case 'Inferred': return 'Workout windows are estimated from recording start. Repetition boundaries are not confirmed; they cannot establish that every repetition was completed.'
    case 'WholeRecording': return 'This observation uses the whole recording. Pace describes movement; it does not establish how hard the run felt.'
    default: return 'There is not enough recording detail to assess execution. Missing evidence is not a failed workout.'
  }
}
