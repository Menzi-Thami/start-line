import { addDays, formatDistance, formatDuration, formatPace, type Units } from '../../lib/format'
import type { Activity, PrivateTrainingOutlook, RunAnalysis } from '../../lib/types'

export function trialKm(run: Activity) {
  const plan = run.plan
  if (!plan || plan.sessionType === 'Race' || !/time[ -]trial/i.test(plan.title)) return null
  const named = plan.title.match(/(\d+(?:[.,]\d+)?)\s*k(?:m)?\s* time[ -]trial/i)
  const km = named?.[1] ? Number(named[1].replace(',', '.')) : plan.workKm
  return km > 0 && Number.isFinite(km) ? km : null
}

function pacing(run: Activity, units: Units) {
  const splits = run.splits.filter(s => Math.abs(s.distanceKm - 1) <= 0.02 && s.paceSecondsPerKm > 0 && Number.isFinite(s.paceSecondsPerKm))
  const work = splits.filter(s => s.role === 'Work')
  const sample = work.length >= 2 ? work : splits
  if (sample.length < 2) return ''
  const fast = sample.reduce((a, b) => a.paceSecondsPerKm <= b.paceSecondsPerKm ? a : b)
  const next = sample.find(s => s.number === fast.number + 1)
  const pace = (p: number) => formatPace(p, units)
  const label = sample === work ? 'Work splits' : 'Whole session'
  return label + ' · Fastest full kilometre was km ' + fast.number + ' at ' + pace(fast.paceSecondsPerKm)
    + (next ? ', followed by ' + pace(next.paceSecondsPerKm) + '.' : '.')
}

export function trialReview(run: Activity, km: number, units: Units) {
  const effort = run.bestEfforts.find(e => Math.abs(e.distanceMetres - km * 1000) < 0.5 && e.seconds > 0 && Number.isFinite(e.seconds))
  const distance = formatDistance(km, units)
  const seconds = effort?.seconds ?? (run.distanceKm === km && run.elapsedSeconds > 0 ? run.elapsedSeconds : null)
  const best = effort?.previousBestSeconds
  const result = seconds ? (effort ? 'Fastest recorded ' : 'Whole recording · ') + distance + ' in ' + formatDuration(seconds) + ' elapsed · ' + formatPace(seconds / km, units)
    : 'No separate ' + distance + ' elapsed result was recorded.'
  const evidence = []
  if (seconds && best && best > 0) {
    const gap = Math.round(seconds - best)
    evidence.push(gap === 0 ? 'Level with your other best to the second.' : formatDuration(Math.abs(gap)) + (gap < 0 ? ' faster' : ' slower') + ' than your other best of ' + formatDuration(best) + '.')
  }
  const d = run.detected
  if (!seconds && d && d.workKm > 0 && d.workPaceSecondsPerKm && d.workPaceSecondsPerKm > 0) {
    evidence.push('Faster sections totalled ' + formatDistance(d.workKm, units) + ' at ' + formatPace(d.workPaceSecondsPerKm, units) + '. Adding sections together cannot establish a continuous result.')
  }
  if (seconds && !effort) evidence.push('The session distance is rounded. This is the whole elapsed time, not a verified best effort.')
  if (effort) evidence.push('The clock includes stops. The fastest stretch can differ from your watch lap.')
  if (run.kind === 'TreadmillRun') evidence.push('Treadmill distance is estimated. Check the distance before using this as a benchmark.')
  evidence.push(pacing(run, units))
  const full = run.splits.filter(s => Math.abs(s.distanceKm - 1) <= 0.02 && s.paceSecondsPerKm > 0)
  if (full.length >= 4) {
    const pairs = full.slice(0, -1).flatMap((s, i) => {
      const next = full[i + 1]
      return next && next.number === s.number + 1 ? [{ start: s.number, pace: (s.paceSecondsPerKm + next.paceSecondsPerKm) / 2 }] : []
    })
    const fastest = pairs.sort((a, b) => a.pace - b.pace)[0]
    const after = fastest && pairs.find(p => p.start === fastest.start + 2)
    if (fastest && after) evidence.push('Kilometres ' + fastest.start + '–' + (fastest.start + 1) + ' averaged ' + formatPace(fastest.pace, units) + ', then ' + formatPace(after.pace, units) + ' for the next two. Check terrain and lap boundaries before attributing the change to fatigue.')
  }
  const goal = run.plan?.goalPaceSecondsPerKm
  if (seconds && goal && goal > 0 && run.kind !== 'TreadmillRun') {
    evidence.push('Race goal ' + formatPace(goal, units) + '. ' + (seconds / km < goal
      ? 'You beat that pace over ' + distance + '. A longer sustained effort will show how long you can hold it.'
      : 'You didn’t beat that pace here. Check the route and recovery before revising your target.'))
  }
  const next = run.plan?.nextDate === addDays(run.localDate, 1) && /long run/i.test(run.plan.nextTitle ?? '')
  const action = (seconds ? 'Aim for even pacing across the next test.' : 'Check your watch lap or upload the original recording to verify the test.')
    + (next ? ' With a long run the following day, keep it easy and skip the fast finish if your legs still feel heavy.' : ' Recover before the next hard session.')
  return { result, evidence: evidence.filter(Boolean), action }
}

export function sessionReview(run: Activity, units: Units, analysis: RunAnalysis | null) {
  const type = run.plan?.sessionType ?? run.detected?.type
  const lines: string[] = []
  let comparedWork = false
  const stages = run.sessionAssessment?.alignment === 'Unavailable' ? [] : run.workoutExecution?.stages ?? []
  const reps = stages.filter(s => s.kind === 'Run' && s.coverage >= 0.95 && (s.paceSecondsPerKm ?? 0) > 0)
  const pace = (p: number) => formatPace(p, units)
  const measured = run.sessionAssessment?.observedPaceSecondsPerKm
  const goal = run.plan?.goalPaceSecondsPerKm
  if (type === 'Intervals' || type === 'CruiseIntervals' || type === 'Fartlek' || type === 'Hills') {
    if (reps.length >= 2) {
      const first = reps[0]!.paceSecondsPerKm!
      const last = reps[reps.length - 1]!.paceSecondsPerKm!
      const recoveries = stages.filter(s => s.kind === 'Recover' && s.elapsedSeconds > 0)
      lines.push('First to last of ' + reps.length + ' covered work stages · ' + pace(first) + ' → ' + pace(last) + '.')
      if (recoveries.length) lines.push('Average recovery ' + formatDuration(recoveries.reduce((sum, s) => sum + s.elapsedSeconds, 0) / recoveries.length) + '.')
      lines.push(last > first * 1.05 ? 'For equal reps on similar terrain, start more conservatively and take the full recovery.' : 'Keep recoveries consistent so you can compare each rep.')
    } else lines.push('The recording doesn’t separate enough work stages to compare repetitions. Use watch laps for work and recovery.')
  } else if (type?.includes('LongRun') || type === 'ProgressionRun') {
    const full = run.splits.filter(s => Math.abs(s.distanceKm - 1) <= 0.02 && s.paceSecondsPerKm > 0)
    if (full.length >= 6) {
      const avg = (part: typeof full) => part.reduce((total, s) => total + s.paceSecondsPerKm, 0) / part.length
      const start = avg(full.slice(0, 3)), end = avg(full.slice(-3))
      lines.push('First and last three full kilometres · ' + pace(start) + ' → ' + pace(end) + '.')
      lines.push(end > start * 1.05 ? 'You slowed late. Review hills, early pace and fuelling before adding faster kilometres.' : 'Compare this finish with your next long run on similar terrain. Practise race fuelling as the distance grows.')
    } else lines.push('Build comfortable distance before adding a faster finish.')
  } else if (type === 'Tempo' || type === 'Steady' || type === 'RacePace') {
    if (measured && measured > 0) lines.push('Assessed pace ' + pace(measured) + (type === 'RacePace' && goal ? ' · goal ' + pace(goal) : '') + '.')
    const work = run.splits.filter(s => s.role === 'Work' && Math.abs(s.distanceKm - 1) <= 0.02 && s.paceSecondsPerKm > 0)
    if (work.length >= 2) {
      comparedWork = true
      const first = work[0]!, last = work[work.length - 1]!
      lines.push('First and last full work kilometres · ' + pace(first.paceSecondsPerKm) + ' → ' + pace(last.paceSecondsPerKm) + '.')
    }
    lines.push(type === 'RacePace' ? 'Check whether you can hold goal pace late in a long run before increasing the target.' : 'Keep the work section even. Extend it once you can finish at the same pace you started.')
  } else if (type === 'Recovery' || type === 'Easy' || type === 'EasyWithStrides' || type === 'Shakeout') {
    const prev = analysis?.analysis.previous
    if (prev && prev.heartRateHigherBy != null && Math.abs(prev.slowerBySecondsPerKm) <= 5) {
      const change = prev.heartRateHigherBy
      lines.push('At a similar pace your average heart rate was ' + (change === 0 ? 'unchanged' : Math.abs(change) + ' bpm ' + (change > 0 ? 'higher' : 'lower')) + ' than on ' + prev.date + '. Heat and hills can affect this.')
    }
    lines.push(type === 'Recovery' ? 'Keep this a recovery day. If your legs still feel heavy, defer faster work.' : 'Use a conversational pace. Compare heart rate on similar routes before speeding up.')
  }
  if (type === 'TimeTrial') lines.push('This looks like a sustained effort. Compare the elapsed best efforts below with a previous test over the same distance.')
  if (lines.length && !reps.length && !type?.includes('LongRun') && !comparedWork) lines.unshift(pacing(run, units))
  return lines.filter(Boolean)
}

/** Apply the same evidence and range checks as the plan outlook. */
export function paceOutlook(outlook: PrivateTrainingOutlook, km: number, units: Units) {
  const { centralSeconds: middle, lowerSeconds: low, upperSeconds: high } = outlook
  if (outlook.status !== 'Estimate' || !(outlook.evidenceCount > 0) || !middle || !low || !high
    || ![km, low, middle, high].every(n => n > 0 && Number.isFinite(n)) || low > middle || middle > high) return null
  return {
    label: outlook.projectionOnly ? 'Provisional speed projection' : 'Estimated finish',
    finish: formatDuration(middle) + ' · ' + formatPace(middle / km, units),
    range: formatPace(low / km, units) + ' – ' + formatPace(high / km, units),
  }
}
