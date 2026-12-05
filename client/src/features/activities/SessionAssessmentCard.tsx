import { formatPace, formatPaceRange, type Units } from '../../lib/format'
import type { SessionAssessment } from '../../lib/types'
import { assessmentAdvice, alignmentAdvice, COMPLETION, CONFIDENCE, EXECUTION, PURPOSE } from './session-assessment'
import './workout-stages.css'

const UNKNOWN: SessionAssessment = { purpose: 'Unstructured', completion: 'Unknown', execution: 'NotAssessed',
  confidence: 'Unknown', alignment: 'Unavailable', observedPaceSecondsPerKm: null,
  guideFastestSecondsPerKm: null, guideSlowestSecondsPerKm: null, stages: [] }

/** Separate recorded volume from execution and evidence quality. No universal success percentage. */
export function SessionAssessmentCard({ assessment: supplied, units }: { assessment?: SessionAssessment | null; units: Units }) {
  const assessment = supplied ?? UNKNOWN
  const pace = assessment.observedPaceSecondsPerKm
  const fast = assessment.guideFastestSecondsPerKm
  const slow = assessment.guideSlowestSecondsPerKm
  const hasPace = pace != null && Number.isFinite(pace) && pace > 0
  const hasFast = fast != null && Number.isFinite(fast) && fast > 0
  const hasRange = hasFast && slow != null && Number.isFinite(slow) && slow >= fast
  return <section className="ra-card session-assessment" aria-label="Session assessment">
    <h3>Session assessment</h3>
    {supplied && <p className="session-purpose">{PURPOSE[assessment.purpose]}</p>}
    <dl className="session-assessment-facts">
      <div><dt>Completion</dt><dd>{COMPLETION[assessment.completion]}</dd></div>
      <div><dt>Execution</dt><dd>{EXECUTION[assessment.execution]}</dd></div>
      <div><dt>Confidence</dt><dd>{CONFIDENCE[assessment.confidence]}</dd></div>
    </dl>
    {hasPace && hasFast && <p className="field-help">{assessment.purpose === 'Race' && assessment.alignment === 'WholeRecording' ? 'Elapsed average pace, including stops' : 'Observed pace'} {formatPace(pace, units)} · {hasRange
      ? `guide ${formatPaceRange(fast, slow, units)}` : `easy pace guide: no faster than ${formatPace(fast, units)}`}{assessment.confidence === 'Estimated' && assessment.alignment === 'Inferred' ? ' · estimated section' : ''}.</p>}
    <p>{supplied ? assessmentAdvice(assessment) : 'A session-specific assessment is not available for this recording. Your recorded statistics and prescription remain below.'}</p>
    <p className="field-help">{alignmentAdvice(assessment)}</p>
  </section>
}
