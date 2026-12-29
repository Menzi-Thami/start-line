import { useState } from 'react'
import { formatDistance, formatPace, KM_PER_MILE, type Units } from '../../lib/format'
import type { Activity } from '../../lib/types'
import { distanceGap, paceGap, raceBlocks } from './race-review'

const answers = [
  ['I finished', 'Use your official finish time to assess the race goal. Moving pace excludes stops.'],
  ['I stopped early', 'Compare only the distance you ran. Note what led you to stop before revising your goal.'],
  ['My recording is incomplete', 'Check your watch file or official result before drawing conclusions about the finish.'],
]

export function RaceReview({ run, units }: { run: Activity, units: Units }) {
  const [answer, choose] = useState<number | null>(null)
  const plan = run.plan
  if (!plan || !(plan.plannedKm > 0)) return <p>Check your official result for your finish time.</p>
  const scale = units === 'mi' ? KM_PER_MILE : 1
  const gap = distanceGap(plan.actualKm, plan.plannedKm, scale)
  const fast = plan.targetFastestSecondsPerKm ?? plan.goalPaceSecondsPerKm
  const slow = plan.targetSlowestSecondsPerKm ?? plan.goalPaceSecondsPerKm
  const pace = paceGap(plan.actualPaceSecondsPerKm, fast, slow, scale)
  const blocks = raceBlocks(run.splits, plan.actualKm)
  const fade = run.review.fadeFromSplit
  const index = fade == null ? -1 : fade - 1
  const before = run.splits[index - 1]
  const at = run.splits[index]
  const after = run.splits[index + 1]
  const sustained = blocks.length > 0 && before && at && after && after.distanceKm >= 0.995
    && at.paceSecondsPerKm > before.paceSecondsPerKm && after.paceSecondsPerKm > before.paceSecondsPerKm
  const first = blocks[0]
  const last = blocks[blocks.length - 1]
  const change = blocks.length > 1 ? paceGap(last.pace, first.pace, first.pace, scale) : null
  const delta = (seconds: number) => Math.abs(seconds) + ' s/' + units + (seconds > 0 ? ' slower' : ' faster')
  return <>
    <p>Your recording covers {Math.round(100 * plan.actualKm / plan.plannedKm)}% of the planned distance
      {gap !== 0 && <> ({Math.abs(gap)} {units} {gap < 0 ? 'shorter' : 'longer'})</>}.
      {pace != null && <> Your moving pace was {pace === 0 ? 'on target' : delta(pace) + ' than prescribed'}.</>}
    </p>
    <p>Distance alone cannot confirm your finish. How did the race end?</p>
    {answers.map(([label], i) => <div key={label}><button type="button" className="link-button"
      aria-pressed={answer === i} onClick={() => choose(i)}>{answer === i ? '✓ ' : ''}{label}</button></div>)}
    <p className="field-help" aria-live="polite">{answer != null && answers[answer][1]} This choice is for this view only. It does not change your result or plan.</p>
    {change == null ? <p>There are too few comparable splits to tell where your pace changed.</p> : <>
      <h4>How your pace changed</h4>
      <p>From {formatDistance(last.start, units)} to {formatDistance(last.end, units)} you ran {change === 0 ? 'at the same pace as' : delta(change) + ' than'} the opening {formatDistance(first.end, units)} ({formatPace(last.pace, units)} vs {formatPace(first.pace, units)}).</p>
      {sustained && <p>At {formatDistance(index, units)}, your pace went from {formatPace(before.paceSecondsPerKm, units)} to {formatPace(at.paceSecondsPerKm, units)}. The next split was also slower than the earlier pace at {formatPace(after.paceSecondsPerKm, units)}. The splits alone cannot explain why.</p>}
      <details className="run-more"><summary>Compare complete sections</summary>
        {blocks.map(b => <p key={b.start}>{formatDistance(b.start, units)} – {formatDistance(b.end, units)} · {formatPace(b.pace, units)}
          {b.hr != null && <> · {b.hr} bpm</>}{b.elevation != null && <> · net {b.elevation} m</>}</p>)}
        <p>Only equal sections are compared. See Splits and pace for the remaining distance.</p>
      </details>
      <h4>What to check next</h4>
      <p>{change > 0 ? 'Compare the climbs and effort in those sections. If the route was similar, check whether your recent long runs also slowed late before changing your goal.' :
        'You held or improved your pace across the two sections. Compare your official time with your goal before setting your next target.'}</p>
    </>}
  </>
}
