import type { SessionAssessment } from '../../lib/types'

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

export function alignmentAdvice(assessment: SessionAssessment, trial = false): string {
  if (assessment.purpose === 'Race' && assessment.alignment === 'WholeRecording')
    return 'This observation uses recorded elapsed time, including stops. It does not establish an official finish result.'
  if (trial && assessment.alignment === 'Inferred')
    return 'The trial is judged on its quickest time over the distance, stops included, wherever in the recording you ran it.'
  switch (assessment.alignment) {
    case 'Inferred': return 'Workout windows are estimated from recording start. Repetition boundaries are not confirmed; they cannot establish that every repetition was completed.'
    case 'WholeRecording': return 'This observation uses the whole recording. Pace describes movement; it does not establish how hard the run felt.'
    default: return 'There is not enough recording detail to assess execution. Missing evidence is not a failed workout.'
  }
}
