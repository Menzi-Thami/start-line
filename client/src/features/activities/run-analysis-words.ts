import { count } from '../../lib/plural'
import { formatDate, formatDistance, formatDuration, formatPace, type Units } from '../../lib/format'
import type { RunAnalysis } from '../../lib/types'
import { BODY_AREAS } from '../coaching/check-in-copy'
import { WHY } from '../coaching/coach-reasons'
import { paceBy, paceGap } from './race-review'

type Analysis = RunAnalysis['analysis']
type Fact = Analysis['facts'][number]
type Cause = Analysis['causes'][number]
type Shift = NonNullable<Analysis['shift']>

/** Words only. Every number and every code here comes from the API's rules; nothing is worked out or guessed in this file. */

const firstStretch = (a: Analysis, units: Units) => formatDistance(a.sections[0]?.toKm ?? 1, units)

export function shiftLine(shift: Shift, units: Units): string {
  const by = paceGap(shift.afterPaceSecondsPerKm, shift.beforePaceSecondsPerKm, units)
  return `From ${formatDistance(shift.fromKm, units)} you ran ${paceBy(by, units)} ${by > 0 ? 'slower' : 'quicker'}: ${formatPace(shift.afterPaceSecondsPerKm, units)}, after ${formatPace(shift.beforePaceSecondsPerKm, units)} up to there.`
}

export function shiftDetail(shift: Shift): string | null {
  const parts: string[] = []
  if (shift.heartRateBefore != null && shift.heartRateAfter != null) parts.push(`Your heart rate went from ${shift.heartRateBefore} to ${shift.heartRateAfter} bpm.`)
  if (shift.climbPerKmBefore != null && shift.climbPerKmAfter != null)
    parts.push(`Height change went from ${signed(shift.climbPerKmBefore)} to ${signed(shift.climbPerKmAfter)} m per km.`)
  return parts.join(' ') || null
}

const signed = (metres: number) => (metres > 0 ? `+${metres}` : metres < 0 ? `−${Math.abs(metres)}` : '0')

export function factLine(fact: Fact, a: Analysis, units: Units): string {
  const value = fact.value ?? 0
  switch (fact.kind) {
    case 'EvenPace': return 'You held an even pace from start to finish.'
    case 'PaceVaried': return `Your pace went up and down, by up to ${paceBy(inUnits(value, units), units)}, with no single point where it changed.`
    case 'FinishedFaster':
    case 'SlowedDown': return a.shift ? shiftLine(a.shift, units) : 'Your pace changed along the way.'
    case 'OnTargetPace': return `Your average pace, ${formatPace(value, units)}, was within 2% of your target.`
    case 'QuickerThanTarget': return `Your average pace was ${paceBy(inUnits(value, units), units)} quicker than your target.`
    case 'StartedFast': return `Your first ${firstStretch(a, units)} was ${paceBy(inUnits(value, units), units)} quicker than target.`
    case 'HeartRateHeld': return 'Your heart rate held steady for your pace.'
    case 'HeartRateClimbed': return `Your heart rate climbed ${value}% for the same pace in the second half.`
    case 'RepsHeld': return 'Your last repeat was as strong as your first.'
    case 'RepsFaded': return `Your last repeat was ${paceBy(inUnits(value, units), units)} slower than your first.`
    case 'StoppedOnTheWay': return `You stood still for ${formatDuration(value)} in total.`
  }
}

const inUnits = (secondsPerKm: number, units: Units) => (units === 'mi' ? secondsPerKm * 1.609344 : secondsPerKm)

/** A possible explanation with its evidence. Worded as "might", because the numbers can't prove a reason. */
export function causeLine(cause: Cause, analysis: RunAnalysis, units: Units): { title: string; why: string } {
  const a = analysis.analysis
  const value = cause.value ?? 0
  const other = cause.other ?? 0
  const race = a.purpose === 'Race'
  switch (cause.kind) {
    case 'Pacing': return { title: 'The start', why: `Your first ${firstStretch(a, units)} was ${paceBy(inUnits(value, units), units)} quicker than target, and you slowed later.` }
    case 'Climbing': return { title: 'The route', why: `The slower part changed height by ${signed(value)} m per km, against ${signed(other)} m per km before it.` }
    case 'TiredLegs': return {
      title: 'Tired legs',
      why: cause.value != null && cause.other != null && cause.other <= cause.value + 2
        ? `You slowed without your heart rate going up (${cause.value} bpm, then ${cause.other}). That points to the legs more than the lungs.`
        : 'You said you had cramps, and you slowed late.',
    }
    case 'Endurance': return { title: 'Endurance', why: value > 0
      ? `Your longest run logged in the six weeks before was ${formatDistance(value, units)}. ${race ? 'For this race we’d look for' : 'For this distance we’d look for'} about ${formatDistance(other, units)}.`
      : 'No long run logged in the six weeks before was finished as planned.' }
    case 'LongRunsFading': return { title: 'Endurance', why: 'Your recent long runs got harder towards the end too.' }
    case 'MissedTraining': return { title: 'Missed training', why: `You skipped ${value} of the ${other} planned runs you logged in the six weeks before.` }
    case 'TiredBeforehand': return { title: 'Tired going in', why: `${count(value, 'run')} in the week before felt harder than planned, or left you sore or unwell.` }
    case 'Unwell': return { title: 'Feeling unwell', why: 'You said you were ill.' }
    case 'Pain': return { title: 'Pain', why: `You said ${analysis.feedback?.painArea ? `your ${BODY_AREAS[analysis.feedback.painArea].toLowerCase()} hurt` : 'something hurt'} enough to change how you ran.` }
    case 'Target': return { title: 'The target', why: goalLine(a.goal, units) ?? 'Your earlier runs pointed to a slower time.' }
  }
}

const UNKNOWN: Record<Analysis['unknowns'][number], string> = {
  WeatherFuelAndSleep: 'The weather, what you ate and drank, and how you slept. We don’t record them.',
  HeartRate: 'Your heart rate. It isn’t saved with this run. Taperday keeps it only if you allow it in Account.',
  Elevation: 'The hills. This recording doesn’t have full height data.',
  RecentTraining: 'Your endurance going in. Too few long runs were logged in the six weeks before.',
  HowItFelt: 'How it felt. Check in on this run to add it.',
  PaceChange: 'Whether your pace changed. There aren’t enough full kilometres recorded to compare.',
  RaceTarget: 'Whether the target was realistic. There’s no recent race or time trial to judge it by.',
}
/** Race day has no check-in, so a racer is never sent to one. */
export const unknownLine = (kind: Analysis['unknowns'][number], race: boolean) => (race && kind === 'HowItFelt' ? 'How it felt. A watch can’t see that.' : UNKNOWN[kind])

const FOCUS: Record<Analysis['focus'][number], { title: string; how: string }> = {
  RecoverFirst: { title: 'Recover first', how: 'Keep your next runs short and easy until your legs feel normal.' },
  SortThePain: { title: 'Look after the pain', how: 'Don’t run hard on it. If it’s still there in a few days, see a physio.' },
  StartSlower: { title: 'Start slower', how: 'Hold the opening stretch at target pace, even when it feels too easy.' },
  LongerLongRuns: { title: 'Longer long runs', how: 'Build your long run a little at a time, and finish each one feeling strong.' },
  EasierLongRuns: { title: 'Easier long runs', how: 'Slow them down until the last few kilometres feel like the first.' },
  RacePaceOnTiredLegs: { title: 'Race pace on tired legs', how: 'Practise your race pace late in a long run, not only when you’re fresh.' },
  KeepEasyEasy: { title: 'Keep easy runs easy', how: 'Start slower. You should be able to chat the whole way.' },
  Hills: { title: 'Hills', how: 'Run some of your easy runs on a hilly route, by effort rather than pace.' },
  Regularity: { title: 'Run more regularly', how: 'A short run beats a skipped one. Steady weeks do more than big ones.' },
  CheckTheTarget: { title: 'Set the next target from a test', how: 'Run a race or time trial first, and pick a time it supports.' },
  EvenReps: { title: 'Even repeats', how: 'Run the first one a little slower, so the last one matches it.' },
  KeepGoing: { title: 'Nothing to fix', how: 'Keep going as planned.' },
}
export const focusLine = (kind: Analysis['focus'][number]) => FOCUS[kind]

export function goalLine(goal: Analysis['goal'], units: Units): string | null {
  if (!goal) return null
  if (goal.kind === 'NotEnoughEvidence' || goal.effortMetres == null || goal.effortSeconds == null || goal.predictedSeconds == null || !goal.effortDate)
    return 'We can’t say. There’s no recent race or time trial to judge it by.'
  const evidence = `${formatDistance(goal.effortMetres / 1000, units)} in ${formatDuration(goal.effortSeconds)} on ${formatDate(goal.effortDate)} pointed to about ${formatDuration(Math.round(goal.predictedSeconds / 30) * 30)} for this race.`
  return `${goal.kind === 'Supported' ? 'Yes, your running supported it.' : goal.kind === 'Stretch' ? 'It was a stretch.' : 'It was probably too quick for now.'} ${evidence}`
}

export function previousLine(analysis: Analysis, paceSecondsPerKm: number, units: Units): string | null {
  const then = analysis.previous
  if (!then) return null
  const by = paceGap(paceSecondsPerKm, then.paceSecondsPerKm, units)
  const heart = then.heartRateHigherBy
  return `${formatDate(then.date, 'long')}: ${formatDistance(then.distanceKm, units)} at ${formatPace(then.paceSecondsPerKm, units)}. This time you were ${by === 0 ? 'at the same pace' : `${paceBy(by, units)} ${by > 0 ? 'slower' : 'quicker'}`}${
    heart == null ? '' : heart === 0 ? ', at the same heart rate' : `, with your heart rate ${Math.abs(heart)} bpm ${heart > 0 ? 'higher' : 'lower'}`}.`
}

/** What has really happened to the plan. A change is only claimed when it was accepted from a review that read this run, and never pinned on this run alone. */
export function impactLine(impact: RunAnalysis['impact']): string {
  switch (impact.kind) {
    case 'Applied': return `This run was part of the week behind a change you accepted, to your week of ${formatDate(impact.weekStart!, 'long')}. The review looks at the whole week, not one run.${impact.reasons?.length ? ` It said: “${impact.reasons.map(reason => WHY[reason]).join(' ')}”` : ''}`
    case 'NothingChanged': return `No change to your plan is linked to this run.${impact.countsInReview ? ' It counts in your next weekly review, and you’ll see any change before it’s made.' : ''}`
    case 'PlanFinished': return 'This race was the end of your plan, so there are no weeks left in it to change. Choose recovery or your next plan from Home.'
    case 'NoPlan': return 'This run isn’t part of a plan, so it hasn’t changed one.'
  }
}

const STATUS: Record<NonNullable<RunAnalysis['feedback']>['status'], string | null> = {
  Done: null, CutShort: 'You cut it short', SwappedForEasy: 'You ran it easy instead', Skipped: 'You marked it skipped',
}

export function feedbackLine(feedback: RunAnalysis['feedback']): string {
  if (!feedback) return 'You haven’t checked in on this run yet. How it felt is the part a watch can’t see.'
  const said = [
    STATUS[feedback.status],
    feedback.effort != null ? `You rated it ${feedback.effort}/10` : null,
    feedback.pain === 'None' ? null : `${feedback.pain === 'Niggle' ? 'a niggle' : 'pain that changed your running'}${feedback.painArea ? ` (${BODY_AREAS[feedback.painArea].toLowerCase()})` : ''}`,
    feedback.soreness === 'None' ? null : `${feedback.soreness === 'Mild' ? 'mildly' : 'very'} sore legs`,
    feedback.cramps ? 'cramps' : null,
    feedback.ill ? 'feeling ill' : null,
  ].filter(Boolean)
  return `${said.length ? said.join(', ') : 'You ticked it as done'}.`
}
